// Dedicated-device screen behaviour: idle dim, night cap, pixel shift.

import type { DeckSettings } from './protocol';
import { targetBrightness } from './night';
import { hasNative, setNativeBrightness } from './native';

const PIXEL_SHIFT_MS = 10 * 60_000;
const NIGHT_CHECK_MS = 30_000;

export class ScreenController {
  dimmed = $state(false);
  /** Opacity of the black fallback overlay (desktop / no bridge). Always 0 with the native bridge. */
  overlay = $state(0);
  shiftX = $state(0);
  shiftY = $state(0);

  private settings: DeckSettings;
  private idleTimer: ReturnType<typeof setTimeout> | undefined;
  private nightTimer: ReturnType<typeof setInterval> | undefined;
  private shiftTimer: ReturnType<typeof setInterval> | undefined;
  private lastApplied: number | undefined;

  constructor(settings: DeckSettings) {
    this.settings = settings;
  }

  start(): void {
    this.nightTimer = setInterval(() => this.apply(), NIGHT_CHECK_MS);
    this.shiftTimer = setInterval(() => this.shift(), PIXEL_SHIFT_MS);
    this.activity();
  }

  stop(): void {
    clearTimeout(this.idleTimer);
    clearInterval(this.nightTimer);
    clearInterval(this.shiftTimer);
  }

  update(settings: DeckSettings): void {
    this.settings = settings;
    if (!settings.pixelShift) this.shiftX = this.shiftY = 0;
    this.armIdle();
    this.apply();
  }

  /**
   * A touch happened. Returns true if the screen was dimmed: that touch only wakes the deck
   * and must not press anything.
   */
  activity(): boolean {
    const wasDimmed = this.dimmed;
    this.dimmed = false;
    this.armIdle();
    this.apply();
    return wasDimmed;
  }

  private armIdle(): void {
    clearTimeout(this.idleTimer);
    const s = this.settings.idleDimSeconds;
    if (s > 0 && !this.dimmed) {
      this.idleTimer = setTimeout(() => {
        this.dimmed = true;
        this.apply();
      }, s * 1000);
    }
  }

  private apply(): void {
    const level = targetBrightness({
      dimmed: this.dimmed,
      idleBrightness: this.settings.idleBrightness,
      night: this.settings.night,
      now: new Date(),
    });
    if (hasNative()) {
      // native brightness only (no overlay on top); full = system default
      const native = level >= 1 ? -1 : level;
      if (native !== this.lastApplied) {
        setNativeBrightness(native);
        this.lastApplied = native;
      }
      this.overlay = 0;
    } else {
      this.overlay = 1 - level;
    }
  }

  private shift(): void {
    if (!this.settings.pixelShift) return;
    const r = () => Math.round(Math.random() * 6 - 3);
    this.shiftX = r();
    this.shiftY = r();
  }
}
