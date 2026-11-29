<script lang="ts">
  import { onMount } from 'svelte';
  import { DeckConnection, hubUrl } from './lib/connection.svelte';
  import { ScreenController } from './lib/screen.svelte';
  import { settingsOf } from './lib/defaults';
  import { getInfo, keepScreenOn, onNativeEvent } from './lib/native';
  import KeyTile from './components/KeyTile.svelte';
  import Strip from './components/Strip.svelte';

  const conn = new DeckConnection(hubUrl());
  const settings = $derived(settingsOf(conn.config));
  const screen = new ScreenController(settingsOf(null));

  // initial charging state comes from getInfo(); events only report changes
  let charging = $state<boolean | null>(getInfo()?.charging ?? null);

  const page = $derived.by(() => {
    const cfg = conn.config;
    if (!cfg) return null;
    return cfg.pages.find((p) => p.id === conn.view.pageId) ?? cfg.pages.find((p) => p.id === cfg.defaultPage) ?? cfg.pages[0] ?? null;
  });
  const hasStrip = $derived(!!page?.strip?.length);
  const dot = $derived(conn.status !== 'open' ? 'red' : conn.state.agent.online ? 'green' : 'amber');
  const dotTitle = $derived(
    conn.status !== 'open' ? 'Hub unreachable' : conn.state.agent.online ? `PC online (${conn.state.agent.machine ?? ''})` : 'PC offline',
  );

  $effect(() => screen.update(settings));

  onMount(() => {
    conn.start();
    keepScreenOn(true);
    screen.start();

    const offNative = onNativeEvent((e) => {
      if (e.type === 'resume') conn.reconnectNow();
      else if (e.type === 'charging') charging = e.charging;
    });

    // the first touch on a dimmed screen only wakes it; capture phase runs before any key sees it
    const wake = (e: PointerEvent) => {
      if (screen.activity()) {
        e.stopPropagation();
        e.preventDefault();
      }
    };
    const noMenu = (e: Event) => e.preventDefault();
    window.addEventListener('pointerdown', wake, { capture: true });
    window.addEventListener('contextmenu', noMenu);
    const onVisible = () => {
      if (document.visibilityState === 'visible') conn.reconnectNow();
    };
    document.addEventListener('visibilitychange', onVisible);

    return () => {
      offNative();
      window.removeEventListener('pointerdown', wake, { capture: true });
      window.removeEventListener('contextmenu', noMenu);
      document.removeEventListener('visibilitychange', onVisible);
      screen.stop();
      conn.stop();
    };
  });
</script>

<main class="deck" class:linkdown={conn.status !== 'open'} style:transform="translate({screen.shiftX}px, {screen.shiftY}px)">
  {#if page}
    <section class="grid" class:full={!hasStrip}>
      {#each page.keys as key (page.id + '/' + key.id)}
        <KeyTile {key} pageId={page.id} {conn} {settings} />
      {/each}
    </section>
    {#if hasStrip && page.strip}
      <Strip controls={page.strip} pageId={page.id} {conn} {settings} />
    {/if}
  {:else}
    <div class="empty">
      <div class="title">CtrlDeck</div>
      <div class="sub">{conn.status === 'open' ? 'Waiting for the PC to send a layout…' : 'Connecting to the hub…'}</div>
    </div>
  {/if}
</main>

<span class="dot {dot}" title={dotTitle} data-charging={charging}></span>

<div class="toasts" aria-live="polite">
  {#each conn.toasts as t (t.id)}
    <div class="toast">{t.text}</div>
  {/each}
</div>

{#if screen.overlay > 0}
  <div class="dimmer" style:opacity={screen.overlay}></div>
{/if}

<style>
  .deck {
    --gap: clamp(5px, 1.6vh, 12px);
    position: fixed;
    inset: 0;
    display: flex;
    gap: var(--gap);
    padding: var(--gap);
    box-sizing: border-box;
    transition: transform 1.5s ease;
  }
  .grid {
    flex: 0 0 calc(78% - var(--gap) / 2);
    display: grid;
    grid-template-columns: repeat(5, minmax(0, 1fr));
    grid-template-rows: repeat(3, minmax(0, 1fr));
    gap: var(--gap);
    min-width: 0;
    min-height: 0;
  }
  .grid.full {
    flex: 1 1 auto;
  }
  .deck > :global(.strip) {
    flex: 1 1 0;
  }
  .linkdown {
    filter: grayscale(1);
    opacity: 0.55;
  }
  .empty {
    margin: auto;
    text-align: center;
  }
  .empty .title {
    font-size: 2em;
    font-weight: 700;
  }
  .empty .sub {
    margin-top: 0.4em;
    color: #8e98ad;
  }
  .dot {
    position: fixed;
    top: 3px;
    right: 3px;
    width: 8px;
    height: 8px;
    border-radius: 50%;
    pointer-events: none;
    z-index: 5;
  }
  .dot.green {
    background: #34c759;
  }
  .dot.amber {
    background: #ffb020;
  }
  .dot.red {
    background: #ff3b30;
  }
  .toasts {
    position: fixed;
    left: 50%;
    bottom: 14px;
    transform: translateX(-50%);
    display: flex;
    flex-direction: column;
    align-items: center;
    gap: 6px;
    pointer-events: none;
    z-index: 6;
  }
  .toast {
    max-width: 70vw;
    padding: 0.45em 0.9em;
    border-radius: 999px;
    background: rgb(40 16 16 / 0.95);
    box-shadow: inset 0 0 0 1px #ff5a5a;
    color: #ffd9d9;
    font-size: 0.85em;
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
    animation: toast-in 160ms ease-out;
  }
  @keyframes toast-in {
    from {
      transform: translateY(8px);
      opacity: 0;
    }
  }
  .dimmer {
    position: fixed;
    inset: 0;
    background: #000;
    pointer-events: none;
    z-index: 10;
    transition: opacity 600ms ease;
  }
</style>
