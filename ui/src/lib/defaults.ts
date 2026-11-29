import type { DeckConfig, DeckSettings, DeckState, Key, DeckAction, StatePatch } from './protocol';

export const DEFAULT_SETTINGS: DeckSettings = {
  haptics: true,
  idleDimSeconds: 120,
  idleBrightness: 0.25,
  pixelShift: true,
  holdMs: 500,
  doubleTapMs: 300,
};

/** Settings with defaults for anything the config left out (the snapshot fixture omits most). */
export function settingsOf(config: DeckConfig | null | undefined): DeckSettings {
  return { ...DEFAULT_SETTINGS, ...(config?.settings ?? {}) };
}

export function emptyState(): DeckState {
  return {
    hub: { version: '', uptimeSec: 0 },
    agent: { online: false },
    mic: { available: false, muted: false },
    media: { available: false, playing: false, canNext: false, canPrevious: false },
    volume: { master: { level: 0, muted: false }, sessions: [] },
    audioDevices: { outputs: [], inputs: [] },
    foreground: { process: '' },
    stats: { cpuLoad: 0, ramUsedGb: 0, ramTotalGb: 0 },
    toggles: {},
  };
}

const HUB_LOCAL = new Set(['page', 'back']);

function needsPc(a: DeckAction | undefined): boolean {
  return !!a && !HUB_LOCAL.has(a.type);
}

/** Key does something on the PC (greyed while the PC is offline). */
export function keyNeedsPc(key: Key): boolean {
  return needsPc(key.action) || needsPc(key.hold) || needsPc(key.doubleTap) || needsPc(key.toggle?.on) || needsPc(key.toggle?.off);
}

/** Album art is only sent when the track changes: keep it while app/title/artist stay the same (the hub does this too). */
export function withKeptArt(prev: DeckState, patch: StatePatch): StatePatch {
  const m = patch.media;
  const old = prev.media;
  if (!m || m.artDataUrl || !old.artDataUrl || m.app !== old.app || m.title !== old.title || m.artist !== old.artist) return patch;
  return { ...patch, media: { ...m, artDataUrl: old.artDataUrl } };
}
