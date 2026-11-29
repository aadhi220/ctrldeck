// Tap / hold / double-tap recognition for one key. Pure logic with timers; the component feeds
// pointer down/up/cancel and receives triggers.

import type { KeyTriggerKind } from './protocol';

export interface GestureOptions {
  holdMs: number;
  doubleTapMs: number;
  /** Key defines a hold action: hold fires when the threshold is reached. */
  hasHold: boolean;
  /** Key defines a doubleTap action: taps wait doubleTapMs for a second one. Otherwise taps fire at once. */
  hasDoubleTap: boolean;
}

type Phase = 'idle' | 'down' | 'held' | 'waitSecond' | 'secondDown';

export class Gesture {
  private phase: Phase = 'idle';
  private holdTimer: ReturnType<typeof setTimeout> | undefined;
  private tapTimer: ReturnType<typeof setTimeout> | undefined;

  constructor(
    private options: GestureOptions,
    private readonly fire: (trigger: KeyTriggerKind) => void,
  ) {}

  setOptions(options: GestureOptions): void {
    this.options = options;
  }

  get pressed(): boolean {
    return this.phase === 'down' || this.phase === 'secondDown' || this.phase === 'held';
  }

  down(): void {
    this.clearHold();
    if (this.phase === 'waitSecond') {
      clearTimeout(this.tapTimer);
      this.tapTimer = undefined;
      this.phase = 'secondDown';
    } else {
      this.phase = 'down';
    }
    if (this.options.hasHold) {
      this.holdTimer = setTimeout(() => {
        this.holdTimer = undefined;
        this.phase = 'held';
        this.fire('hold');
      }, this.options.holdMs);
    }
  }

  up(): void {
    this.clearHold();
    switch (this.phase) {
      case 'held':
        this.phase = 'idle';
        return;
      case 'secondDown':
        this.phase = 'idle';
        this.fire('doubleTap');
        return;
      case 'down':
        if (this.options.hasDoubleTap) {
          this.phase = 'waitSecond';
          this.tapTimer = setTimeout(() => {
            this.tapTimer = undefined;
            this.phase = 'idle';
            this.fire('tap');
          }, this.options.doubleTapMs);
        } else {
          this.phase = 'idle';
          this.fire('tap');
        }
        return;
      default:
        return; // up without down (e.g. the touch that woke the screen)
    }
  }

  /** Finger left the key or the browser took the pointer: nothing fires (a pending first tap still does). */
  cancel(): void {
    this.clearHold();
    if (this.phase === 'secondDown') {
      // the first tap was real; deliver it rather than lose it
      this.phase = 'idle';
      this.fire('tap');
    } else if (this.phase !== 'waitSecond') {
      this.phase = 'idle';
    }
  }

  dispose(): void {
    this.clearHold();
    clearTimeout(this.tapTimer);
    this.phase = 'idle';
  }

  private clearHold(): void {
    if (this.holdTimer !== undefined) clearTimeout(this.holdTimer);
    this.holdTimer = undefined;
  }
}
