<script lang="ts">
  import { BUILTIN_ICONS, iconKind } from '../lib/icons';
  import CustomIcon from './CustomIcon.svelte';

  let { icon, size = 40 }: { icon: string; size?: number } = $props();
  const kind = $derived(iconKind(icon));
  const Builtin = $derived(BUILTIN_ICONS[icon]);
</script>

{#if kind === 'builtin' && Builtin}
  <Builtin {size} strokeWidth={2} />
{:else if kind === 'custom'}
  <CustomIcon name={icon} {size} />
{:else if kind === 'image'}
  <img src={icon} alt="" draggable="false" style:width="{size}px" style:height="{size}px" />
{:else}
  <span class="emoji" style:font-size="{size * 0.9}px">{icon}</span>
{/if}

<style>
  img {
    object-fit: contain;
    border-radius: 6px;
  }
  .emoji {
    line-height: 1;
  }
</style>
