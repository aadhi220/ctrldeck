// The UI's WebSocket to the hub: handshake, snapshot/patch/view, feedback, ping/pong, reconnect.

import {
  MessageTypes,
  type DeckConfig,
  type DeckState,
  type Envelope,
  type HelloPayload,
  type KeyFeedbackPayload,
  type KeyTriggerKind,
  type SnapshotPayload,
  type StatePatchPayload,
  type View,
  type ErrorPayload,
} from './protocol';
import { emptyState, withKeptArt } from './defaults';

declare const __APP_VERSION__: string;

export type LinkStatus = 'connecting' | 'open' | 'closed';

export interface Flash {
  ok: boolean;
  seq: number;
}

export interface Toast {
  id: number;
  text: string;
}

const PING_MS = 10_000;
const SILENT_MS = 30_000;
const BACKOFF_CAP_MS = 5_000;

export class DeckConnection {
  status = $state<LinkStatus>('connecting');
  config = $state.raw<DeckConfig | null>(null);
  state = $state.raw<DeckState>(emptyState());
  view = $state.raw<View>({ pageId: '', folderStack: [], reason: 'default' });
  flashes = $state.raw<Record<string, Flash>>({});
  toasts = $state.raw<Toast[]>([]);

  private ws: WebSocket | null = null;
  private backoff = 1000;
  private retryTimer: ReturnType<typeof setTimeout> | undefined;
  private pingTimer: ReturnType<typeof setInterval> | undefined;
  private lastReceived = 0;
  private seq = 0;
  private stopped = false;

  constructor(private readonly url: string) {}

  /** Hub reachable and PC agent connected. */
  get pcOnline(): boolean {
    return this.status === 'open' && this.state.agent.online;
  }

  start(): void {
    this.stopped = false;
    this.connect();
  }

  stop(): void {
    this.stopped = true;
    clearTimeout(this.retryTimer);
    this.teardown();
  }

  /** Drop the socket (if any) and connect at once — used when the app returns to the foreground. */
  reconnectNow(): void {
    if (this.stopped) return;
    clearTimeout(this.retryTimer);
    this.backoff = 1000;
    this.teardown();
    this.connect();
  }

  trigger(pageId: string, keyId: string, trigger: KeyTriggerKind): void {
    this.send(MessageTypes.keyTrigger, { pageId, keyId, trigger });
  }

  setControl(pageId: string, controlId: string, value: number, final: boolean): void {
    this.send(MessageTypes.controlSet, { pageId, controlId, value, final });
  }

  selectPage(pageId: string): void {
    this.send(MessageTypes.pageSelect, { pageId });
  }

  toast(text: string): void {
    const id = ++this.seq;
    this.toasts = [...this.toasts.slice(-2), { id, text }];
    setTimeout(() => (this.toasts = this.toasts.filter((t) => t.id !== id)), 2600);
  }

  private connect(): void {
    this.status = 'connecting';
    let ws: WebSocket;
    try {
      ws = new WebSocket(this.url);
    } catch {
      this.scheduleRetry();
      return;
    }
    this.ws = ws;
    ws.onopen = () => {
      if (this.ws !== ws) return;
      this.lastReceived = Date.now();
      const hello: HelloPayload = {
        role: 'ui',
        clientVersion: typeof __APP_VERSION__ === 'string' ? __APP_VERSION__ : '0.0.0',
        screen: {
          width: Math.round(window.screen.width * (window.devicePixelRatio || 1)),
          height: Math.round(window.screen.height * (window.devicePixelRatio || 1)),
        },
      };
      this.send(MessageTypes.hello, hello);
    };
    ws.onmessage = (e) => {
      if (this.ws !== ws) return;
      this.lastReceived = Date.now();
      if (typeof e.data === 'string') this.onMessage(e.data);
    };
    ws.onclose = () => {
      if (this.ws !== ws) return;
      this.teardown();
      this.scheduleRetry();
    };
    ws.onerror = () => {
      // onclose follows
    };
  }

  private onMessage(text: string): void {
    let env: Envelope;
    try {
      env = JSON.parse(text) as Envelope;
    } catch {
      return;
    }
    switch (env.type) {
      case MessageTypes.welcome:
        this.status = 'open';
        this.backoff = 1000;
        this.startPing();
        break;
      case MessageTypes.snapshot: {
        const p = env.payload as SnapshotPayload;
        this.config = p.config ?? null;
        this.state = { ...emptyState(), ...p.state };
        this.view = p.view;
        break;
      }
      case MessageTypes.statePatch: {
        const patch = (env.payload as StatePatchPayload).patch;
        if (patch) this.state = { ...this.state, ...withKeptArt(this.state, patch) }; // each present domain replaces the old one
        break;
      }
      case MessageTypes.view:
        this.view = env.payload as View;
        break;
      case MessageTypes.keyFeedback: {
        const f = env.payload as KeyFeedbackPayload;
        this.flashes = { ...this.flashes, [f.keyId]: { ok: f.ok, seq: ++this.seq } };
        if (!f.ok) this.toast(f.message ?? 'Failed');
        break;
      }
      case MessageTypes.ping:
        this.send(MessageTypes.pong, {}, env.id);
        break;
      case MessageTypes.error: {
        const err = env.payload as ErrorPayload;
        this.toast(`Hub: ${err.message ?? err.code}`);
        break;
      }
      default:
        break; // unknown types are ignored (forward compatible)
    }
  }

  private send(type: string, payload: unknown, id?: string): void {
    const ws = this.ws;
    if (!ws || ws.readyState !== WebSocket.OPEN) return;
    const env: Envelope = { v: 1, type, ts: Date.now(), payload, ...(id ? { id } : {}) };
    ws.send(JSON.stringify(env));
  }

  private startPing(): void {
    clearInterval(this.pingTimer);
    this.pingTimer = setInterval(() => {
      if (Date.now() - this.lastReceived > SILENT_MS) {
        this.reconnectNow(); // hub went silent: the socket is probably dead
        return;
      }
      this.send(MessageTypes.ping, {}, `u${++this.seq}`);
    }, PING_MS);
  }

  private teardown(): void {
    clearInterval(this.pingTimer);
    this.pingTimer = undefined;
    const ws = this.ws;
    this.ws = null;
    if (ws) {
      ws.onopen = ws.onmessage = ws.onclose = ws.onerror = null;
      try {
        ws.close();
      } catch {
        // already closed
      }
    }
    this.status = 'closed';
  }

  private scheduleRetry(): void {
    if (this.stopped) return;
    this.status = 'closed';
    clearTimeout(this.retryTimer);
    const delay = this.backoff;
    this.backoff = Math.min(BACKOFF_CAP_MS, this.backoff * 2);
    this.retryTimer = setTimeout(() => this.connect(), delay);
  }
}

export function hubUrl(): string {
  const proto = location.protocol === 'https:' ? 'wss:' : 'ws:';
  return `${proto}//${location.host}/ws/ui`;
}
