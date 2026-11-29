<script lang="ts">
  import { onDestroy } from 'svelte';
  import type { DeckSettings, SliderControl } from '../lib/protocol';
  import type { DeckConnection } from '../lib/connection.svelte';
  import { SliderThrottle } from '../lib/throttle';
  import { sliderLevel } from '../lib/slider';
  import { vibrate } from '../lib/native';
  import Volume2 from '@lucide/svelte/icons/volume-2';
  import VolumeX from '@lucide/svelte/icons/volume-x';

  let { control, pageId, conn, settings }: { control: SliderControl; pageId: string; conn: DeckConnection; settings: DeckSettings } =
    $props();

  const fromState = $derived(sliderLevel(conn.state, control.target));
  let local = $state<number | null>(null); // while dragging (and briefly after) show the finger's value
  let holdLocalUntil = 0;
  let track: HTMLDivElement;
  let pointer: number | null = null;

  const throttle = new SliderThrottle((v, final) => conn.setControl(pageId, control.id, v, final));
  onDestroy(() => throttle.dispose());

  $effect(() => {
    // once the PC reports a level again, follow it (unless still dragging)
    void fromState;
    if (pointer === null && local !== null && performance.now() > holdLocalUntil) local = null;
  });

  const level = $derived(local ?? fromState?.level ?? 0);
  const disabled = $derived(!conn.pcOnline || fromState === null);

  function valueAt(e: PointerEvent): number {
    const r = track.getBoundingClientRect();
    const v = 1 - (e.clientY - r.top) / r.height;
    return Math.round(Math.max(0, Math.min(1, v)) * 100) / 100;
  }

  function down(e: PointerEvent) {
    if (pointer !== null) return;
    pointer = e.pointerId;
    track.setPointerCapture?.(e.pointerId);
    if (settings.haptics) vibrate(12);
    local = valueAt(e);
    throttle.move(local);
  }

  function move(e: PointerEvent) {
    if (e.pointerId !== pointer) return;
    const v = valueAt(e);
    if (v === local) return;
    local = v;
    throttle.move(v);
  }

  function up(e: PointerEvent) {
    if (e.pointerId !== pointer) return;
    pointer = null;
    const v = valueAt(e);
    local = v;
    holdLocalUntil = performance.now() + 800;
    throttle.release(v);
    setTimeout(() => {
      if (pointer === null) local = null;
    }, 900);
  }
</script>

<div class="slider" class:disabled>
  <div class="value">{Math.round(level * 100)}</div>
  <div
    class="track"
    bind:this={track}
    role="slider"
    aria-label={control.label ?? control.target}
    aria-valuemin={0}
    aria-valuemax={100}
    aria-valuenow={Math.round(level * 100)}
    tabindex="-1"
    onpointerdown={down}
    onpointermove={move}
    onpointerup={up}
    onpointercancel={up}
  >
    <div class="fill" class:muted={fromState?.muted} style:transform="scaleY({level})"></div>
  </div>
  <div class="label">
    {#if fromState?.muted}<VolumeX size={14} />{:else}<Volume2 size={14} />{/if}
    <span>{control.label ?? (control.target === 'master' ? 'Volume' : control.target.replace(/^app:/, '').replace(/\.exe$/i, ''))}</span>
  </div>
</div>

<style>
  .slider {
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 0.35em;
    height: 100%;
    min-height: 0;
    min-width: 0;
    flex: 1;
  }
  .value {
    font-weight: 700;
    font-variant-numeric: tabular-nums;
    font-size: 0.95em;
  }
  .track {
    position: relative;
    flex: 1;
    width: min(100%, 4.2em);
    min-height: 0;
    border-radius: 14px;
    background: #1a2030;
    box-shadow: inset 0 0 0 1px rgb(255 255 255 / 0.06);
    overflow: hidden;
    touch-action: none;
  }
  .fill {
    position: absolute;
    inset: 0;
    background: linear-gradient(to top, #3b7bff, #5fa0ff);
    transform-origin: bottom center;
    will-change: transform;
  }
  .fill.muted {
    background: #5a6275;
  }
  .label {
    display: flex;
    align-items: center;
    gap: 0.3em;
    max-width: 100%;
    font-size: 0.72em;
    color: #a8b0c2;
    white-space: nowrap;
    overflow: hidden;
  }
  .label span {
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .disabled {
    opacity: 0.45;
  }
</style>
