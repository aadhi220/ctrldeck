<script lang="ts">
  import type { MediaState } from '../lib/protocol';
  import Play from '@lucide/svelte/icons/play';
  import Pause from '@lucide/svelte/icons/pause';
  import Music from '@lucide/svelte/icons/music';

  let { media, compact = false }: { media: MediaState; compact?: boolean } = $props();

  const art = $derived(media.artDataUrl);
</script>

<div class="np" class:compact class:idle={!media.available}>
  <div class="art">
    {#if art}
      <img src={art} alt="" draggable="false" />
    {:else}
      <Music size="45%" />
    {/if}
    {#if media.available}
      <span class="state">
        {#if media.playing}<Pause size={14} fill="currentColor" />{:else}<Play size={14} fill="currentColor" />{/if}
      </span>
    {/if}
  </div>
  <div class="text">
    <div class="title">{media.available ? (media.title ?? 'Unknown') : 'Nothing playing'}</div>
    {#if media.available && media.artist}<div class="artist">{media.artist}</div>{/if}
  </div>
</div>

<style>
  .np {
    display: flex;
    align-items: center;
    gap: 0.6em;
    width: 100%;
    height: 100%;
    min-width: 0;
    padding: 0.5em;
    box-sizing: border-box;
    text-align: left;
  }
  .compact {
    flex-direction: column;
    justify-content: center;
    text-align: center;
    gap: 0.35em;
  }
  .art {
    position: relative;
    flex: none;
    height: 100%;
    aspect-ratio: 1;
    max-height: 100%;
    border-radius: 10px;
    overflow: hidden;
    background: #1d2330;
    display: grid;
    place-items: center;
    color: #6b7690;
  }
  .compact .art {
    height: auto;
    width: 72%;
  }
  .art img {
    width: 100%;
    height: 100%;
    object-fit: cover;
  }
  .state {
    position: absolute;
    right: 4px;
    bottom: 4px;
    display: grid;
    place-items: center;
    width: 22px;
    height: 22px;
    border-radius: 50%;
    background: rgb(0 0 0 / 0.65);
    color: #fff;
  }
  .text {
    min-width: 0;
    flex: 1;
  }
  .compact .text {
    flex: none;
    width: 100%;
  }
  .title,
  .artist {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .title {
    font-weight: 650;
    font-size: 0.95em;
  }
  .artist {
    color: #a8b0c2;
    font-size: 0.8em;
    margin-top: 0.15em;
  }
  .idle .title {
    color: #7d869a;
    font-weight: 500;
  }
</style>
