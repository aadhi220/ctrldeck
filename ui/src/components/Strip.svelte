<script lang="ts">
  import type { Control, DeckSettings, SliderControl } from '../lib/protocol';
  import type { DeckConnection } from '../lib/connection.svelte';
  import VolumeSlider from './VolumeSlider.svelte';
  import NowPlaying from './NowPlaying.svelte';
  import Stats from './Stats.svelte';

  let { controls, pageId, conn, settings }: { controls: Control[]; pageId: string; conn: DeckConnection; settings: DeckSettings } =
    $props();

  // neighbouring sliders share a row; other controls stack above/below
  type Group = { kind: 'sliders'; items: SliderControl[] } | { kind: 'single'; item: Control };
  const groups = $derived.by(() => {
    const out: Group[] = [];
    for (const c of controls) {
      const last = out[out.length - 1];
      if (c.type === 'slider') {
        if (last?.kind === 'sliders') last.items.push(c);
        else out.push({ kind: 'sliders', items: [c] });
      } else {
        out.push({ kind: 'single', item: c });
      }
    }
    return out;
  });
</script>

<aside class="strip">
  {#each groups as g, i (i)}
    {#if g.kind === 'sliders'}
      <div class="sliders">
        {#each g.items as s (s.id)}
          <VolumeSlider control={s} {pageId} {conn} {settings} />
        {/each}
      </div>
    {:else if g.item.type === 'nowPlaying'}
      <div class="card np" class:dim={!conn.pcOnline}><NowPlaying media={conn.state.media} compact /></div>
    {:else if g.item.type === 'stats'}
      <div class="card" class:dim={!conn.pcOnline}><Stats stats={conn.state.stats} /></div>
    {/if}
  {/each}
</aside>

<style>
  .strip {
    display: flex;
    flex-direction: column;
    gap: var(--gap);
    min-height: 0;
    min-width: 0;
  }
  .sliders {
    display: flex;
    gap: var(--gap);
    flex: 1;
    min-height: 0;
  }
  .card {
    flex: none;
    border-radius: 16px;
    background: #141925;
    box-shadow: inset 0 0 0 1px rgb(255 255 255 / 0.06);
    overflow: hidden;
    transition: opacity 200ms ease;
  }
  .card.np {
    height: 42%;
    font-size: 0.85em;
  }
  .dim {
    opacity: 0.45;
  }
</style>
