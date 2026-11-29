import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Gesture, type GestureOptions } from '../lib/gesture';
import type { KeyTriggerKind } from '../lib/protocol';

const base: GestureOptions = { holdMs: 500, doubleTapMs: 300, hasHold: false, hasDoubleTap: false };

function setup(opts: Partial<GestureOptions> = {}) {
  const fired: KeyTriggerKind[] = [];
  const g = new Gesture({ ...base, ...opts }, (t) => fired.push(t));
  return { g, fired };
}

describe('gesture', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('tap fires immediately on release when there is no doubleTap', () => {
    const { g, fired } = setup();
    g.down();
    vi.advanceTimersByTime(2000); // a long press without a hold action is still a tap
    expect(fired).toEqual([]);
    g.up();
    expect(fired).toEqual(['tap']);
  });

  it('hold fires at the threshold, release afterwards fires nothing', () => {
    const { g, fired } = setup({ hasHold: true });
    g.down();
    vi.advanceTimersByTime(499);
    expect(fired).toEqual([]);
    vi.advanceTimersByTime(1);
    expect(fired).toEqual(['hold']);
    g.up();
    expect(fired).toEqual(['hold']);
  });

  it('short press on a hold key is a tap', () => {
    const { g, fired } = setup({ hasHold: true });
    g.down();
    vi.advanceTimersByTime(200);
    g.up();
    vi.advanceTimersByTime(1000);
    expect(fired).toEqual(['tap']);
  });

  it('doubleTap within the window', () => {
    const { g, fired } = setup({ hasDoubleTap: true });
    g.down();
    g.up();
    vi.advanceTimersByTime(150);
    expect(fired).toEqual([]);
    g.down();
    g.up();
    expect(fired).toEqual(['doubleTap']);
    vi.advanceTimersByTime(1000);
    expect(fired).toEqual(['doubleTap']);
  });

  it('single tap on a doubleTap key fires after the window', () => {
    const { g, fired } = setup({ hasDoubleTap: true });
    g.down();
    g.up();
    vi.advanceTimersByTime(299);
    expect(fired).toEqual([]);
    vi.advanceTimersByTime(1);
    expect(fired).toEqual(['tap']);
    g.down();
    g.up();
    vi.advanceTimersByTime(300);
    expect(fired).toEqual(['tap', 'tap']);
  });

  it('cancel (finger slid off) fires nothing; up without down is ignored', () => {
    const { g, fired } = setup({ hasHold: true });
    g.down();
    g.cancel();
    vi.advanceTimersByTime(1000);
    g.up();
    expect(fired).toEqual([]);
  });

  it('uses updated thresholds', () => {
    const { g, fired } = setup({ hasHold: true });
    g.setOptions({ ...base, hasHold: true, holdMs: 1000 });
    g.down();
    vi.advanceTimersByTime(600);
    expect(fired).toEqual([]);
    vi.advanceTimersByTime(400);
    expect(fired).toEqual(['hold']);
  });
});
