import type { DeckState } from './protocol';

/** Current level for a slider target: "master" or "app:Process.exe" (case-insensitive). Null = no such session. */
export function sliderLevel(state: DeckState, target: string): { level: number; muted: boolean } | null {
  if (target === 'master') return state.volume.master;
  if (!target.startsWith('app:')) return null;
  const app = target.slice(4).toLowerCase();
  const s = state.volume.sessions.find((x) => x.app.toLowerCase() === app);
  return s ? { level: s.level, muted: s.muted } : null;
}
