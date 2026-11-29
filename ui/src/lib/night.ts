// Night window and brightness rules for the deck screen.

import type { NightSettings } from './protocol';

/** "HH:mm" → minutes after midnight, or null if malformed. */
export function parseHHmm(text: string): number | null {
  const m = /^([01]\d|2[0-3]):([0-5]\d)$/.exec(text.trim());
  return m ? Number(m[1]) * 60 + Number(m[2]) : null;
}

/** True when `now` is inside [from, to). Windows may cross midnight (23:00–07:00). from == to → never. */
export function inNightWindow(now: Date, from: string, to: string): boolean {
  const f = parseHHmm(from);
  const t = parseHHmm(to);
  if (f === null || t === null || f === t) return false;
  const m = now.getHours() * 60 + now.getMinutes();
  return f < t ? m >= f && m < t : m >= f || m < t;
}

/**
 * Screen brightness to apply: 1 = full (the native side may map this to "system default"),
 * the night brightness caps everything during the night window, idle dim lowers it further.
 */
export function targetBrightness(opts: { dimmed: boolean; idleBrightness: number; night?: NightSettings; now: Date }): number {
  let level = 1;
  if (opts.night && inNightWindow(opts.now, opts.night.from, opts.night.to)) level = Math.min(level, opts.night.brightness);
  if (opts.dimmed) level = Math.min(level, opts.idleBrightness);
  return Math.max(0, Math.min(1, level));
}
