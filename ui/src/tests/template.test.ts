import { describe, expect, it } from 'vitest';
import { formatTemplate, formatValue, getBool, getPath, MISSING } from '../lib/template';
import { emptyState, withKeptArt } from '../lib/defaults';
import { sliderLevel } from '../lib/slider';
import type { DeckState } from '../lib/protocol';

const state: DeckState = {
  ...emptyState(),
  mic: { available: true, muted: true },
  stats: { cpuLoad: 0.123, ramUsedGb: 9.06, ramTotalGb: 15.7, gpu: { name: 'RTX', load: 0.5, tempC: 47.6, vramUsedGb: 1, vramTotalGb: 8 } },
  volume: { master: { level: 0.42, muted: false }, sessions: [{ id: 's', app: 'Spotify.exe', name: 'Spotify', level: 0.8, muted: true }] },
  media: { available: true, playing: true, title: 'Song', artist: 'Band', canNext: true, canPrevious: true },
};

describe('state paths', () => {
  it('reads nested values and array indices', () => {
    expect(getPath(state, 'mic.muted')).toBe(true);
    expect(getPath(state, 'stats.gpu.tempC')).toBe(47.6);
    expect(getPath(state, 'volume.sessions.0.app')).toBe('Spotify.exe');
    expect(getPath(state, 'volume.sessions.3.app')).toBeUndefined();
    expect(getPath(state, 'nope.deeper')).toBeUndefined();
    expect(getPath(state, 'mic.muted.x')).toBeUndefined();
    expect(getPath(state, 'toString')).toBeUndefined(); // no prototype lookups
  });

  it('getBool is true only for true', () => {
    expect(getBool(state, 'mic.muted')).toBe(true);
    expect(getBool(state, 'mic.available')).toBe(true);
    expect(getBool(state, 'stats.cpuLoad')).toBe(false);
    expect(getBool(state, undefined)).toBe(false);
  });

  it('slider levels for master and app sessions', () => {
    expect(sliderLevel(state, 'master')?.level).toBe(0.42);
    expect(sliderLevel(state, 'app:spotify.EXE')).toEqual({ level: 0.8, muted: true });
    expect(sliderLevel(state, 'app:Discord.exe')).toBeNull();
  });
});

describe('label templates', () => {
  it('formats pct, int and decimals', () => {
    expect(formatTemplate('CPU {stats.cpuLoad:pct}', state)).toBe('CPU 12%');
    expect(formatTemplate('{stats.gpu.tempC:int}°', state)).toBe('48°');
    expect(formatTemplate('{stats.ramUsedGb:1} / {stats.ramTotalGb:1} GB', state)).toBe('9.1 / 15.7 GB');
    expect(formatTemplate('{media.title} – {media.artist}', state)).toBe('Song – Band');
  });

  it('unknown paths render as a dash', () => {
    expect(formatTemplate('{nope.path}', state)).toBe(MISSING);
    expect(formatTemplate('x{stats.gpu:pct}y', state)).toBe(`x${MISSING}y`);
    expect(formatTemplate('{media.album:pct}', state)).toBe(MISSING);
  });

  it('leaves text without templates alone', () => {
    expect(formatTemplate('Plain {', state)).toBe('Plain {');
    expect(formatTemplate('Mic', state)).toBe('Mic');
  });

  it('formats raw values', () => {
    expect(formatValue(3)).toBe('3');
    expect(formatValue(0.12345)).toBe('0.12');
    expect(formatValue(true)).toBe('true');
    expect(formatValue('x', 'weird')).toBe('x');
    expect(formatValue(0.5, '0')).toBe('1');
  });
});

describe('album art', () => {
  it('keeps art while the track is the same', () => {
    const prev = { ...state, media: { ...state.media, artDataUrl: 'data:image/png;base64,AA' } };
    const paused = withKeptArt(prev, { media: { ...state.media, playing: false } });
    expect(paused.media?.artDataUrl).toBe('data:image/png;base64,AA');
    const next = withKeptArt(prev, { media: { ...state.media, title: 'Other' } });
    expect(next.media?.artDataUrl).toBeUndefined();
    const otherApp = withKeptArt(prev, { media: { ...state.media, app: 'Brave.UserData.Default' } });
    expect(otherApp.media?.artDataUrl).toBeUndefined();
  });
});
