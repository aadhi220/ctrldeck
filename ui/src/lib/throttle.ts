// Slider sends: at most one per interval while dragging (newest value wins), final on release at once.

export class SliderThrottle {
  private last = -Infinity;
  private pending: number | undefined;
  private timer: ReturnType<typeof setTimeout> | undefined;

  constructor(
    private readonly send: (value: number, final: boolean) => void,
    private readonly intervalMs = 50,
    private readonly now: () => number = () => performance.now(),
  ) {}

  move(value: number): void {
    const elapsed = this.now() - this.last;
    if (this.timer === undefined && elapsed >= this.intervalMs) {
      this.emit(value, false);
      return;
    }
    this.pending = value;
    if (this.timer === undefined) {
      this.timer = setTimeout(() => {
        this.timer = undefined;
        if (this.pending !== undefined) {
          const v = this.pending;
          this.pending = undefined;
          this.emit(v, false);
        }
      }, Math.max(0, this.intervalMs - elapsed));
    }
  }

  release(value: number): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    this.pending = undefined;
    this.emit(value, true);
  }

  dispose(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
  }

  private emit(value: number, final: boolean): void {
    this.last = this.now();
    this.send(value, final);
  }
}
