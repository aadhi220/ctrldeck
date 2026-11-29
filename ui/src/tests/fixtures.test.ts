// Every docs/protocol-fixtures/*.json must match protocol.ts: typed assignments (checked by
// svelte-check during the build) plus runtime checks of the discriminators.
import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import {
  MessageTypes,
  PAGE_COLUMNS,
  PAGE_ROWS,
  type ActionInvokePayload,
  type ActionResultPayload,
  type Control,
  type ControlSetPayload,
  type DeckAction,
  type DeckConfig,
  type Envelope,
  type HelloPayload,
  type KeyFeedbackPayload,
  type KeyTriggerPayload,
  type SnapshotPayload,
  type StatePatchPayload,
  type WelcomePayload,
} from '../lib/protocol';
import { BUILTIN_ICONS, CUSTOM_ICONS, iconKind } from '../lib/icons';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
const fixtureDir = join(root, 'docs', 'protocol-fixtures');
const files = readdirSync(fixtureDir).filter((f) => f.endsWith('.json'));

const ACTION_TYPES = new Set<DeckAction['type']>([
  'hotkey',
  'open',
  'text',
  'run',
  'multi',
  'delay',
  'media',
  'mic',
  'volume',
  'audioOutput',
  'system',
  'page',
  'back',
]);
const CONTROL_TYPES = new Set<Control['type']>(['slider', 'nowPlaying', 'stats']);
const TRIGGERS = new Set(['tap', 'hold', 'doubleTap']);

function checkAction(a: DeckAction): void {
  expect(ACTION_TYPES.has(a.type), `action type ${a.type}`).toBe(true);
  if (a.type === 'multi') a.steps.forEach(checkAction);
}

function checkConfig(c: DeckConfig): void {
  expect(c.version).toBe(1);
  expect(typeof c.defaultPage).toBe('string');
  for (const p of c.pages) {
    for (const k of p.keys) {
      expect(k.row + (k.rowSpan ?? 1)).toBeLessThanOrEqual(PAGE_ROWS);
      expect(k.col + (k.colSpan ?? 1)).toBeLessThanOrEqual(PAGE_COLUMNS);
      for (const a of [k.action, k.hold, k.doubleTap, k.toggle?.on, k.toggle?.off]) if (a) checkAction(a);
    }
    for (const s of p.strip ?? []) expect(CONTROL_TYPES.has(s.type)).toBe(true);
  }
}

describe('protocol fixtures', () => {
  it('found the fixtures', () => expect(files.length).toBeGreaterThanOrEqual(10));

  it.each(files)('%s parses and matches protocol.ts', (file) => {
    const env = JSON.parse(readFileSync(join(fixtureDir, file), 'utf8')) as Envelope;
    expect(env.v).toBe(1);
    expect(typeof env.ts).toBe('number');
    expect(Object.values(MessageTypes)).toContain(env.type);

    switch (env.type) {
      case MessageTypes.hello: {
        const p = env.payload as HelloPayload;
        expect(['agent', 'ui']).toContain(p.role);
        if (p.role === 'ui') expect(p.screen?.width).toBeGreaterThan(0);
        else expect(p.token).toMatch(/^[0-9a-f]+$/);
        break;
      }
      case MessageTypes.welcome: {
        const p = env.payload as WelcomePayload;
        expect(p.protocol).toBe(1);
        break;
      }
      case MessageTypes.snapshot: {
        const p = env.payload as SnapshotPayload;
        if (p.config) checkConfig(p.config);
        expect(typeof p.state.agent.online).toBe('boolean');
        expect(['default', 'manual', 'profile']).toContain(p.view.reason);
        expect(Array.isArray(p.view.folderStack)).toBe(true);
        break;
      }
      case MessageTypes.statePatch: {
        const p = env.payload as StatePatchPayload;
        expect(typeof p.patch).toBe('object');
        if (p.patch.volume) expect(p.patch.volume.master.level).toBeGreaterThanOrEqual(0);
        break;
      }
      case MessageTypes.actionInvoke: {
        const p = env.payload as ActionInvokePayload;
        expect(TRIGGERS.has(p.trigger)).toBe(true);
        checkAction(p.action);
        break;
      }
      case MessageTypes.actionResult: {
        const p = env.payload as ActionResultPayload;
        expect(typeof p.ok).toBe('boolean');
        break;
      }
      case MessageTypes.keyTrigger: {
        const p = env.payload as KeyTriggerPayload;
        expect(TRIGGERS.has(p.trigger)).toBe(true);
        break;
      }
      case MessageTypes.controlSet: {
        const p = env.payload as ControlSetPayload;
        expect(p.value).toBeGreaterThanOrEqual(0);
        expect(p.value).toBeLessThanOrEqual(1);
        expect(typeof p.final).toBe('boolean');
        break;
      }
      case MessageTypes.keyFeedback: {
        const p = env.payload as KeyFeedbackPayload;
        expect(typeof p.ok).toBe('boolean');
        break;
      }
      default:
        throw new Error(`no check for fixture type ${env.type}`);
    }
  });

  it('sample config/deck.json matches protocol.ts', () => {
    checkConfig(JSON.parse(readFileSync(join(root, 'config', 'deck.json'), 'utf8')) as DeckConfig);
  });
});

describe('built-in icons', () => {
  // the list from PROTOCOL.md "Built-in icon names"
  const names = (
    'mic micOff play pause playPause stop previous next speaker speakerOff headphones volumeUp volumeDown code globe ' +
    'terminal folder folderOpen back home screenshot desktop lock sleep power build search git download upload save ' +
    'settings timer camera cameraOff discord spotify chat mail calendar star bolt cpu gpu'
  ).split(' ');

  it('every name has an icon', () => {
    for (const n of names) expect(['builtin', 'custom'], n).toContain(iconKind(n));
    expect(Object.keys(BUILTIN_ICONS).length + CUSTOM_ICONS.length).toBe(names.length);
  });

  it('other icons are emoji text or images', () => {
    expect(iconKind('🎧')).toBe('text');
    expect(iconKind('data:image/png;base64,AA')).toBe('image');
    expect(iconKind('https://example.com/x.png')).toBe('image');
    expect(iconKind('http://example.com/x.png')).toBe('text');
  });
});
