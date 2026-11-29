<script lang="ts">
  // Hand-drawn icons in Lucide's style (24×24, stroke = currentColor).
  let { name, size = 24 }: { name: string; size?: number | string } = $props();
</script>

<svg
  xmlns="http://www.w3.org/2000/svg"
  width={size}
  height={size}
  viewBox="0 0 24 24"
  fill="none"
  stroke="currentColor"
  stroke-width="2"
  stroke-linecap="round"
  stroke-linejoin="round"
  aria-hidden="true"
>
  {#if name === 'playPause'}
    <path d="M3 5.5v13l8-6.5z" />
    <path d="M15 5v14" />
    <path d="M20 5v14" />
  {:else if name === 'spotify'}
    <circle cx="12" cy="12" r="10" />
    <path d="M7 9.5c3.5-1 7.5-.6 10.5 1" />
    <path d="M7.6 12.8c2.9-.8 6-.4 8.4.9" />
    <path d="M8.3 15.9c2.2-.5 4.4-.3 6.3.7" />
  {:else if name === 'discord'}
    <path d="M7 6.5c1.6-.8 3.2-1.1 5-1.1s3.4.3 5 1.1c1.6 2.4 2.6 5.3 2.6 8.7-1.4 1.2-3 2-4.6 2.4l-1-1.8c-1.3.3-2.7.3-4 0l-1 1.8c-1.6-.4-3.2-1.2-4.6-2.4 0-3.4 1-6.3 2.6-8.7z" />
    <circle cx="9.3" cy="12.2" r="1.2" />
    <circle cx="14.7" cy="12.2" r="1.2" />
  {/if}
</svg>
