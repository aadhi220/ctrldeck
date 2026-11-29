import { describe, expect, it } from 'vitest';
import { inNightWindow, parseHHmm, targetBrightness } from '../lib/night';

const at = (h: number, m = 0) => new Date(2026, 10, 28, h, m);

describe('night window', () => {
  it('parses HH:mm', () => {
    expect(parseHHmm('07:30')).toBe(450);
    expect(parseHHmm('24:00')).toBeNull();
    expect(parseHHmm('7:30')).toBeNull();
  });

  it('crosses midnight', () => {
    expect(inNightWindow(at(23, 0), '23:00', '07:00')).toBe(true);
    expect(inNightWindow(at(2, 15), '23:00', '07:00')).toBe(true);
    expect(inNightWindow(at(6, 59), '23:00', '07:00')).toBe(true);
    expect(inNightWindow(at(7, 0), '23:00', '07:00')).toBe(false);
    expect(inNightWindow(at(22, 59), '23:00', '07:00')).toBe(false);
    expect(inNightWindow(at(12, 0), '23:00', '07:00')).toBe(false);
  });

  it('same-day windows and degenerate ones', () => {
    expect(inNightWindow(at(13, 0), '12:00', '14:00')).toBe(true);
    expect(inNightWindow(at(14, 0), '12:00', '14:00')).toBe(false);
    expect(inNightWindow(at(13, 0), '12:00', '12:00')).toBe(false);
    expect(inNightWindow(at(13, 0), 'bad', '12:00')).toBe(false);
  });

  it('night caps brightness, idle dims further', () => {
    const night = { from: '23:00', to: '07:00', brightness: 0.05 };
    expect(targetBrightness({ dimmed: false, idleBrightness: 0.25, night, now: at(12) })).toBe(1);
    expect(targetBrightness({ dimmed: true, idleBrightness: 0.25, night, now: at(12) })).toBe(0.25);
    expect(targetBrightness({ dimmed: false, idleBrightness: 0.25, night, now: at(1) })).toBe(0.05);
    expect(targetBrightness({ dimmed: true, idleBrightness: 0.25, night, now: at(1) })).toBe(0.05);
    expect(targetBrightness({ dimmed: true, idleBrightness: 0.01, night, now: at(1) })).toBe(0.01);
    expect(targetBrightness({ dimmed: false, idleBrightness: 0.25, now: at(1) })).toBe(1);
  });
});
