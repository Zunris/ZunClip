<script lang="ts">
  // Lecteur vidéo sobre : barre de progression avec marqueurs, temps précis, son, plein écran.
  import { timecode } from '../lib/format';
  import { Play, Pause, Volume2, VolumeX, Maximize } from '@lucide/svelte';

  let { src, markers = [], fps = 60, autoplay = true, currentTime = $bindable(0), paused = $bindable(true), video = $bindable() }: {
    src: string; markers?: number[]; fps?: number; autoplay?: boolean; currentTime?: number; paused?: boolean; video?: HTMLVideoElement;
  } = $props();

  let duration = $state(0);
  let muted = $state(false);
  let volume = $state(0.8);
  let box: HTMLElement;
  let scrubbing = false;
  let error = $state(false);

  function seekFrom(e: PointerEvent, el: HTMLElement) {
    const r = el.getBoundingClientRect();
    currentTime = Math.max(0, Math.min(duration, ((e.clientX - r.left) / r.width) * duration));
  }
  function key(e: KeyboardEvent) {
    if ((e.target as HTMLElement).closest('input, textarea')) return;
    if (e.key === ' ' || e.key === 'k') { e.preventDefault(); paused = !paused; }
    if (e.key === 'ArrowLeft') currentTime = Math.max(0, currentTime - (e.shiftKey ? 1 / fps : 5));
    if (e.key === 'ArrowRight') currentTime = Math.min(duration, currentTime + (e.shiftKey ? 1 / fps : 5));
    if (e.key === 'm') muted = !muted;
    if (e.key === 'f') box.requestFullscreen?.();
  }
</script>

<svelte:window onkeydown={key} />

<div class="player" bind:this={box}>
  {#if error}
    <div class="err muted">Ce fichier ne peut pas être lu ici.</div>
  {:else}
    <video bind:this={video} {src} {autoplay} bind:currentTime bind:paused bind:duration bind:muted bind:volume
      onclick={() => (paused = !paused)} onerror={() => (error = true)} preload="metadata"></video>
  {/if}
  <div class="controls">
    <button class="b" onclick={() => (paused = !paused)} aria-label={paused ? 'Lecture' : 'Pause'}>
      {#if paused}<Play size={16} fill="currentColor" strokeWidth={0} />{:else}<Pause size={16} fill="currentColor" strokeWidth={0} />{/if}
    </button>
    <span class="num t">{timecode(currentTime)}</span>
    <div class="progress" role="slider" tabindex="-1" aria-label="Position" aria-valuemin={0} aria-valuemax={duration} aria-valuenow={currentTime}
      onpointerdown={(e) => { scrubbing = true; (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId); seekFrom(e, e.currentTarget as HTMLElement); }}
      onpointermove={(e) => scrubbing && seekFrom(e, e.currentTarget as HTMLElement)}
      onpointerup={() => (scrubbing = false)}>
      <div class="rail"><div class="played" style:width="{duration ? (currentTime / duration) * 100 : 0}%"></div></div>
      {#each markers as m}<span class="marker" style:left="{duration ? (m / duration) * 100 : 0}%" title="Marqueur à {timecode(m)}"></span>{/each}
    </div>
    <span class="num t faint">{timecode(duration)}</span>
    <button class="b" onclick={() => (muted = !muted)} aria-label={muted ? 'Activer le son' : 'Couper le son'}>
      {#if muted || volume === 0}<VolumeX size={16} strokeWidth={1.75} />{:else}<Volume2 size={16} strokeWidth={1.75} />{/if}
    </button>
    <input class="vol" type="range" min="0" max="1" step="0.01" bind:value={volume} aria-label="Volume" style:--p="{volume * 100}%" />
    <button class="b" onclick={() => box.requestFullscreen?.()} aria-label="Plein écran"><Maximize size={15} strokeWidth={1.75} /></button>
  </div>
</div>

<style>
  .player { position: relative; display: flex; flex-direction: column; height: 100%; min-height: 0; background: var(--stage); }
  video { flex: 1; min-height: 0; width: 100%; object-fit: contain; background: var(--stage); cursor: pointer; }
  .err { flex: 1; display: grid; place-items: center; }
  .controls { display: flex; align-items: center; gap: 10px; height: 44px; padding: 0 12px; background: var(--surface); border-top: 1px solid var(--line); }
  .b { width: 28px; height: 28px; display: grid; place-items: center; border-radius: var(--r); color: var(--text-2); }
  .b:hover { color: var(--text); background: var(--raised); }
  .t { font-size: 12px; min-width: 56px; }
  .progress { position: relative; flex: 1; height: 24px; display: flex; align-items: center; cursor: pointer; }
  .rail { width: 100%; height: 4px; border-radius: 2px; background: var(--line-strong); overflow: hidden; }
  .progress:hover .rail { height: 6px; }
  .played { height: 100%; background: var(--text); }
  .marker { position: absolute; top: 4px; width: 2px; height: 16px; margin-left: -1px; background: var(--accent); border-radius: 1px; pointer-events: none; }
  .vol { width: 72px; appearance: none; height: 16px; background: transparent; }
  .vol::-webkit-slider-runnable-track { height: 3px; border-radius: 2px; background: linear-gradient(to right, var(--text-2) 0 var(--p), var(--line-strong) var(--p)); }
  .vol::-webkit-slider-thumb { appearance: none; width: 10px; height: 10px; margin-top: -3.5px; border-radius: 50%; background: var(--text); }
  :global(:fullscreen) video { cursor: default; }
</style>
