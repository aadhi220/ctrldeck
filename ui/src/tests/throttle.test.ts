import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { SliderThrottle } from '../lib/throttle';

describe('slider throttle', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function setup() {
    const sent: [number, boolean][] = [];
    const t = new SliderThrottle((v, f) => sent.push([v, f]), 50, () => Date.now());
    return { t, sent };
  }

  it('sends the first move at once, then at most one per 50 ms (newest wins)', () => {
    const { t, sent } = setup();
    t.move(0.1);
    t.move(0.2);
    t.move(0.3);
    expect(sent).toEqual([[0.1, false]]);
    vi.advanceTimersByTime(50);
    expect(sent).toEqual([
      [0.1, false],
      [0.3, false],
    ]);
  });

  it('never exceeds 20 per second during a long drag', () => {
    const { t, sent } = setup();
    for (let i = 0; i < 1000; i++) {
      t.move(i / 1000);
      vi.advanceTimersByTime(1); // a move every millisecond for one second
    }
    expect(sent.length).toBeLessThanOrEqual(21);
    expect(sent.length).toBeGreaterThanOrEqual(19);
  });

  it('release sends final immediately and drops the pending value', () => {
    const { t, sent } = setup();
    t.move(0.1);
    t.move(0.2);
    t.release(0.25);
    expect(sent).toEqual([
      [0.1, false],
      [0.25, true],
    ]);
    vi.advanceTimersByTime(200);
    expect(sent).toHaveLength(2);
  });
});
