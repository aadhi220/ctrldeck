// The Android wrapper's bridge (PROTOCOL.md §8). Every call is optional; the desktop browser has none.

export interface CtrlDeckNative {
  vibrate(ms: number): void;
  setBrightness(level: number): void;
  keepScreenOn(on: boolean): void;
  getInfo(): string;
  openLauncherChooser(): void;
}

export interface NativeInfo {
  appVersion?: string;
  android?: string;
  model?: string;
  charging?: boolean;
  /** 0–100, or -1 if unknown */
  battery?: number;
}

export type NativeEvent = { type: 'charging'; charging: boolean } | { type: 'resume' };

declare global {
  interface Window {
    CtrlDeckNative?: CtrlDeckNative;
  }
}

function bridge(): CtrlDeckNative | undefined {
  return typeof window === 'undefined' ? undefined : window.CtrlDeckNative;
}

export const hasNative = (): boolean => !!bridge();

export function vibrate(ms: number): void {
  const n = bridge();
  try {
    if (n) n.vibrate(ms);
    else navigator.vibrate?.(ms);
  } catch {
    // haptics are a nicety
  }
}

/** Native brightness: 0.01..1, or -1 for the system default. Returns false when there is no bridge. */
export function setNativeBrightness(level: number): boolean {
  const n = bridge();
  if (!n) return false;
  try {
    n.setBrightness(level);
    return true;
  } catch {
    return false;
  }
}

export function keepScreenOn(on: boolean): void {
  try {
    bridge()?.keepScreenOn(on);
  } catch {
    // ignore
  }
}

export function getInfo(): NativeInfo | null {
  const n = bridge();
  if (!n) return null;
  try {
    return JSON.parse(n.getInfo()) as NativeInfo;
  } catch {
    return null;
  }
}

export function openLauncherChooser(): void {
  try {
    bridge()?.openLauncherChooser();
  } catch {
    // ignore
  }
}

export function onNativeEvent(handler: (e: NativeEvent) => void): () => void {
  const listener = (e: Event) => {
    const detail = (e as CustomEvent<NativeEvent>).detail;
    if (detail && typeof detail === 'object' && 'type' in detail) handler(detail);
  };
  window.addEventListener('ctrldeck-native', listener);
  return () => window.removeEventListener('ctrldeck-native', listener);
}
