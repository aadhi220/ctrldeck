<script lang="ts">
  import { onDestroy } from 'svelte';
  import type { DeckSettings, Key } from '../lib/protocol';
  import type { DeckConnection } from '../lib/connection.svelte';
  import { Gesture } from '../lib/gesture';
  import { formatTemplate, getBool } from '../lib/template';
  import { keyNeedsPc } from '../lib/defaults';
  import { offVariant } from '../lib/icons';
  import { vibrate } from '../lib/native';
  import DeckIcon from './DeckIcon.svelte';
  import NowPlaying from './NowPlaying.svelte';
  import Stats from './Stats.svelte';
  import Clock from './Clock.svelte';

  let { key, pageId, conn, settings }: { key: Key; pageId: string; conn: DeckConnection; settings: DeckSettings } = $props();

  const st = $derived(conn.state);
  const toggleOn = $derived(
    key.toggle ? (key.toggle.state ? getBool(st, key.toggle.state) : st.toggles[key.id] === true) : false,
  );
  const active = $derived(getBool(st, key.active));
  const offIcon = $derived(toggleOn ? offVariant(key.icon) : undefined);
  const icon = $derived(
    key.icon === 'playPause' ? (st.media.playing ? 'pause' : 'play') : (offIcon ?? key.icon),
  );
  const label = $derived(key.label ? formatTemplate(key.label, st) : '');
  const interactive = $derived(!!(key.action || key.hold || key.doubleTap || key.toggle));
  const stale = $derived(keyNeedsPc(key) && !conn.pcOnline);
  const widgetStale = $derived((key.widget === 'nowPlaying' || key.widget === 'stats') && !conn.pcOnline);
  const flash = $derived(conn.flashes[key.id]);
  const hasHold = $derived(!!key.hold);

  let pressed = $state(false);
  let pointer: number | null = null;

  const options = () => ({
    holdMs: settings.holdMs,
    doubleTapMs: settings.doubleTapMs,
    hasHold: !!key.hold,
    hasDoubleTap: !!key.doubleTap,
  });

  const gesture = new Gesture(options(), (trigger) => {
    if (trigger === 'hold' && settings.haptics) vibrate(25);
    conn.trigger(pageId, key.id, trigger);
  });

  $effect(() => gesture.setOptions(options()));
  onDestroy(() => gesture.dispose());

  function down(e: PointerEvent) {
    if (!interactive || pointer !== null) return;
    pointer = e.pointerId;
    (e.currentTarget as HTMLElement).setPointerCapture?.(e.pointerId);
    pressed = true;
    if (settings.haptics) vibrate(15);
    gesture.down();
  }

  function up(e: PointerEvent) {
    if (e.pointerId !== pointer) return; // e.g. the touch that only woke the screen
    pointer = null;
    pressed = false;
    const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
    const inside = e.clientX >= r.left && e.clientX <= r.right && e.clientY >= r.top && e.clientY <= r.bottom;
    if (inside) gesture.up();
    else gesture.cancel();
  }

  function cancel(e: PointerEvent) {
    if (e.pointerId !== pointer) return;
    pointer = null;
    pressed = false;
    gesture.cancel();
  }
</script>

<div
  class="key"
  class:interactive
  class:pressed
  class:active
  class:on={toggleOn && !offIcon}
  class:muted={!!offIcon}
  class:stale
  class:widget={!!key.widget}
  style:grid-row="{key.row + 1} / span {key.rowSpan ?? 1}"
  style:grid-column="{key.col + 1} / span {key.colSpan ?? 1}"
  style:--key-bg={key.color}
  role={interactive ? 'button' : undefined}
  aria-label={key.label ?? key.icon ?? key.id}
  onpointerdown={down}
  onpointerup={up}
  onpointercancel={cancel}
>
  {#if key.widget}
    <div class="widget-body" class:dim={widgetStale}>
      {#if key.widget === 'nowPlaying'}
        <NowPlaying media={st.media} compact={(key.colSpan ?? 1) === 1} />
      {:else if key.widget === 'stats'}
        <Stats stats={st.stats} vertical={(key.colSpan ?? 1) === 1} />
      {:else}
        <Clock />
      {/if}
    </div>
  {:else}
    {#if icon}
      <span class="icon" class:solo={!label}><DeckIcon {icon} size={48} /></span>
    {/if}
    {#if label}
      <span class="label" class:big={!icon}>{label}</span>
    {/if}
  {/if}

  {#if pressed && hasHold}
    <span class="hold" style:animation-duration="{settings.holdMs}ms"></span>
  {/if}
  {#key flash?.seq}
    {#if flash}
      <span class="flash" class:ok={flash.ok} class:err={!flash.ok}></span>
    {/if}
  {/key}
</div>

<style>
  .key {
    position: relative;
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    gap: 0.3em;
    min-width: 0;
    min-height: 0;
    overflow: hidden;
    border-radius: 16px;
    background: var(--key-bg, #1a2030);
    color: #f2f5fa;
    box-shadow: inset 0 0 0 1px rgb(255 255 255 / 0.06);
    transition:
      transform 80ms ease-out,
      background-color 150ms ease,
      opacity 200ms ease;
    contain: layout paint;
  }
  .key.widget {
    background: var(--key-bg, #141925);
  }
  .key.pressed {
    transform: scale(0.94);
    background: color-mix(in srgb, var(--key-bg, #1a2030) 80%, white);
  }
  .key.active {
    background: var(--key-bg, #1f3a6b);
    box-shadow:
      inset 0 0 0 2px #5b9dff,
      0 0 0 0 transparent;
  }
  .key.on {
    background: #2459c4;
  }
  .key.muted {
    background: #c42b2b;
    box-shadow: inset 0 0 0 2px #ff7a7a;
  }
  .key.stale {
    opacity: 0.38;
  }
  .icon {
    display: grid;
    place-items: center;
    line-height: 0;
  }
  .icon :global(svg),
  .icon :global(img) {
    width: var(--icon-size);
    height: var(--icon-size);
  }
  .icon.solo :global(svg),
  .icon.solo :global(img) {
    width: calc(var(--icon-size) * 1.2);
    height: calc(var(--icon-size) * 1.2);
  }
  .icon :global(.emoji) {
    font-size: var(--icon-size) !important;
  }
  .label {
    max-width: 92%;
    font-size: 0.82em;
    font-weight: 600;
    line-height: 1.15;
    text-align: center;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
    font-variant-numeric: tabular-nums;
  }
  .label.big {
    font-size: 1.15em;
    white-space: normal;
  }
  .widget-body {
    width: 100%;
    height: 100%;
    transition: opacity 200ms ease;
  }
  .widget-body.dim {
    opacity: 0.45;
  }
  .hold {
    position: absolute;
    inset: 0;
    background: rgb(255 255 255 / 0.18);
    transform-origin: bottom center;
    transform: scaleY(0);
    animation-name: hold-fill;
    animation-timing-function: linear;
    animation-fill-mode: forwards;
    pointer-events: none;
  }
  @keyframes hold-fill {
    to {
      transform: scaleY(1);
    }
  }
  .flash {
    position: absolute;
    inset: 0;
    border-radius: inherit;
    pointer-events: none;
    opacity: 0;
    animation: flash 650ms ease-out;
  }
  .flash.ok {
    box-shadow: inset 0 0 0 3px #3ddc84;
    background: rgb(61 220 132 / 0.22);
  }
  .flash.err {
    box-shadow: inset 0 0 0 3px #ff5a5a;
    background: rgb(255 90 90 / 0.3);
    animation-duration: 1100ms;
  }
  @keyframes flash {
    0% {
      opacity: 1;
    }
    100% {
      opacity: 0;
    }
  }
</style>
