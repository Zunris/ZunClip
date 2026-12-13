<script lang="ts">
  // VU-mètre horizontal : niveau RMS (barre pleine), crête (trait fin) ; zones verte / ambre / rouge
  // délimitées comme sur une console (−18 dB et −6 dB). Animé à 60 i/s par lissage côté interface.
  let { peak = -90, rms = -90, muted = false, height = 6 }: { peak?: number; rms?: number; muted?: boolean; height?: number } = $props();

  const floor = -60;
  const pos = (db: number) => Math.max(0, Math.min(1, (db - floor) / -floor));

  let shownRms = $state(0), shownPeak = $state(0), hold = $state(0);
  let holdAt = 0;
  $effect(() => {
    let raf = 0;
    const tick = () => {
      const target = muted ? 0 : pos(rms), tp = muted ? 0 : pos(peak);
      // montée rapide, descente douce (comme un vrai VU-mètre)
      shownRms += (target - shownRms) * (target > shownRms ? 0.6 : 0.12);
      shownPeak += (tp - shownPeak) * (tp > shownPeak ? 0.8 : 0.1);
      const now = performance.now();
      if (tp >= hold) { hold = tp; holdAt = now; } else if (now - holdAt > 900) hold = Math.max(tp, hold - 0.012);
      raf = requestAnimationFrame(tick);
    };
    raf = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(raf);
  });
  const g = pos(-18), a = pos(-6);
</script>

<div class="meter" class:muted style:height="{height}px" role="meter" aria-valuemin={floor} aria-valuemax={0} aria-valuenow={Math.round(peak)} aria-label="Niveau">
  <div class="fill" style:clip-path="inset(0 {100 - shownRms * 100}% 0 0)" style:--g="{g * 100}%" style:--a="{a * 100}%"></div>
  <div class="peak" style:width="{shownPeak * 100}%"></div>
  <div class="hold" style:left="calc({hold * 100}% - 2px)" class:hot={hold > a}></div>
</div>

<style>
  .meter { position: relative; width: 100%; border-radius: 2px; background: var(--bg); overflow: hidden; box-shadow: inset 0 0 0 1px var(--line); }
  .fill {
    position: absolute; inset: 0;
    background: linear-gradient(to right, var(--accent) 0 var(--g), var(--warn) var(--g) var(--a), var(--rec) var(--a) 100%);
  }
  .peak { position: absolute; left: 0; top: 0; bottom: 0; background: color-mix(in srgb, var(--accent) 25%, transparent); }
  .hold { position: absolute; top: 0; bottom: 0; width: 2px; background: var(--text-2); }
  .hold.hot { background: var(--rec); }
  .muted .fill, .muted .peak { opacity: 0.25; }
</style>
