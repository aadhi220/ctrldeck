<script lang="ts">
  let now = $state(new Date());

  $effect(() => {
    // tick on the minute boundary, then every minute
    let timer: ReturnType<typeof setTimeout>;
    const schedule = () => {
      const d = new Date();
      timer = setTimeout(() => {
        now = new Date();
        schedule();
      }, 60_000 - (d.getSeconds() * 1000 + d.getMilliseconds()) + 50);
    };
    schedule();
    return () => clearTimeout(timer);
  });

  const time = $derived(`${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`);
  const date = $derived(now.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' }));
</script>

<div class="clock">
  <div class="time">{time}</div>
  <div class="date">{date}</div>
</div>

<style>
  .clock {
    display: flex;
    flex-direction: column;
    align-items: center;
    justify-content: center;
    height: 100%;
    font-variant-numeric: tabular-nums;
  }
  .time {
    font-size: 2.4em;
    font-weight: 700;
    line-height: 1;
    letter-spacing: 0.02em;
  }
  .date {
    margin-top: 0.3em;
    color: #a8b0c2;
    font-size: 0.85em;
  }
</style>
