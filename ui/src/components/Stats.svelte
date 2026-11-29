<script lang="ts">
  import type { StatsState } from '../lib/protocol';

  let { stats, vertical = false }: { stats: StatsState; vertical?: boolean } = $props();

  const pct = (v: number) => `${Math.round(Math.max(0, Math.min(1, v)) * 100)}%`;
  const ram = $derived(stats.ramTotalGb > 0 ? stats.ramUsedGb / stats.ramTotalGb : 0);
  const rows = $derived([
    { label: 'CPU', value: stats.cpuLoad, text: pct(stats.cpuLoad) },
    { label: 'RAM', value: ram, text: `${stats.ramUsedGb.toFixed(1)} GB` },
    ...(stats.gpu
      ? [{ label: 'GPU', value: stats.gpu.load, text: `${pct(stats.gpu.load)} · ${Math.round(stats.gpu.tempC)}°` }]
      : []),
  ]);
</script>

<div class="stats" class:vertical>
  {#each rows as r (r.label)}
    <div class="row">
      <span class="label">{r.label}</span>
      <span class="bar"><span class="fill" class:hot={r.value > 0.85} style:transform="scaleX({Math.max(0, Math.min(1, r.value))})"></span></span>
      <span class="value">{r.text}</span>
    </div>
  {/each}
</div>

<style>
  .stats {
    display: flex;
    flex-direction: column;
    justify-content: center;
    gap: 0.45em;
    width: 100%;
    height: 100%;
    padding: 0.4em 0.8em;
    box-sizing: border-box;
    font-variant-numeric: tabular-nums;
  }
  .row {
    display: grid;
    grid-template-columns: 2.6em 1fr auto;
    align-items: center;
    gap: 0.5em;
    font-size: 0.85em;
  }
  .vertical .row {
    grid-template-columns: 2.4em 1fr;
  }
  .vertical .bar {
    display: none;
  }
  .label {
    color: #8e98ad;
    font-weight: 600;
    letter-spacing: 0.03em;
  }
  .bar {
    height: 6px;
    border-radius: 3px;
    background: #232a38;
    overflow: hidden;
  }
  .fill {
    display: block;
    height: 100%;
    background: #4f8cff;
    transform-origin: left center;
    transition: transform 0.6s ease;
  }
  .fill.hot {
    background: #ff6b5a;
  }
  .value {
    text-align: right;
    font-weight: 600;
    white-space: nowrap;
  }
</style>
