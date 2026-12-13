<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import type { Media, Preset, Project, CropMode } from '../lib/types';
  import { bytes, duration } from '../lib/format';
  import Modal from './ui/Modal.svelte';
  import Button from './ui/Button.svelte';
  import Segmented from './ui/Segmented.svelte';
  import Toggle from './ui/Toggle.svelte';
  import { Upload, TriangleAlert, Save } from '@lucide/svelte';

  let { media, project, onclose }: { media: Media; project?: Project; onclose: () => void } = $props();

  const presets = $derived(app.state!.presets);
  const groups = $derived([...new Set(presets.map((p) => p.group))]);
  let selectedId = $state(localStorage.getItem('dernier-export') ?? 'discord-25');
  const base = $derived(presets.find((p) => p.id === selectedId) ?? presets[0]);

  // Options modifiables (copie du préréglage choisi)
  let crop = $state<CropMode>('center');
  let audioTracks = $state<'mix' | 'all' | 'none'>('mix');
  let useHardware = $state(true);
  let fps = $state(0);
  let targetMb = $state(0);
  let customMb = $state(15);
  $effect(() => {
    const b = base;
    targetMb = b.targetSizeMb;
    crop = project?.vertical?.mode && b.crop !== 'none' ? project.vertical.mode : b.crop;
    audioTracks = b.audioTracks; useHardware = b.useHardware; fps = b.fps;
  });
  const preset = $derived<Preset>({ ...base, crop, audioTracks, useHardware, fps, targetSizeMb: targetMb === -1 ? Math.max(1, customMb) : targetMb });
  const isVertical = $derived(base.height > base.width && base.width > 0);
  const isReframe = $derived(base.width > 0 && base.height > 0 && Math.abs(base.width / base.height - (media.width || 16) / (media.height || 9)) > 0.02);
  const audioOnly = $derived(['mp3', 'wav', 'flac', 'm4a'].includes(base.container));
  const anim = $derived(['gif', 'webp'].includes(base.container));
  const projectToSend = $derived(project ? { ...project, vertical: { ...project.vertical, mode: crop } } : undefined);
  const dur = $derived(project ? project.segments.reduce((a, s) => a + (s.out - s.in) / (s.speed || 1), 0) : media.duration);

  let estimate = $state<{ bytes: number; width: number; height: number; fps: number; warning: string | null; encoder: string } | null>(null);
  let estimating = $state(false);
  let t = 0;
  $effect(() => {
    const args = { id: media.id, prereglage: $state.snapshot(preset), projet: projectToSend ? $state.snapshot(projectToSend) : undefined };
    clearTimeout(t);
    estimating = true;
    t = window.setTimeout(async () => {
      try { estimate = await call('export.estimer', args); } catch { estimate = null; }
      estimating = false;
    }, 120);
  });

  let busy = $state(false);
  async function run() {
    busy = true;
    localStorage.setItem('dernier-export', selectedId);
    const job = await app.run<any>('export.lancer', { id: media.id, prereglage: $state.snapshot(preset), projet: projectToSend ? $state.snapshot(projectToSend) : undefined });
    busy = false;
    if (job) { app.toast('success', `Export lancé : ${base.name}. Vous pouvez continuer à jouer.`); onclose(); }
  }
  async function saveAsPreset() {
    const name = `${base.name} (perso)`;
    const p: Preset = { ...$state.snapshot(preset), id: Math.random().toString(36).slice(2, 10), name, group: 'Mes préréglages', builtIn: false };
    await app.saveConfig((c) => (c.customExportPresets = [...c.customExportPresets, p]));
    app.state!.presets = [...app.state!.presets, p];
    selectedId = p.id;
    app.toast('success', `Préréglage « ${name} » enregistré`);
  }
  function describe(p: Preset): string {
    if (p.targetSizeMb) return `Moins de ${p.targetSizeMb} Mo`;
    if (['mp3', 'wav', 'flac'].includes(p.container)) return p.audioTracks === 'all' ? 'Un fichier par piste' : p.container.toUpperCase();
    if (p.container === 'gif' || p.container === 'webp') return `${p.width} px de large, ${p.fps} i/s`;
    if (p.width && p.height) return `${p.width}×${p.height}${p.fps ? `, ${p.fps} i/s` : ''}`;
    if (p.height) return `${p.height}p`;
    return p.container.toUpperCase();
  }
  // Aperçu du cadrage : rectangle de sortie et zone de la source gardée
  const frameAspect = $derived(base.width && base.height ? base.width / base.height : (media.width || 16) / (media.height || 9));
</script>

<Modal title="Exporter" {onclose} side width="560px">
  <div class="src">
    {#if isReframe && !audioOnly}
      <div class="framing small" style:--a={frameAspect}>
        <div class="out">
          {#if media.thumb}
            {#if crop === 'blurBackground'}
              <img class="bg" src={media.thumb} alt="" /><img class="fg" src={media.thumb} alt="" />
            {:else}
              <img class="cover" src={media.thumb} alt="" />
            {/if}
          {/if}
        </div>
      </div>
    {:else if media.thumb}<img src={media.thumb} alt="" />{/if}
    <div>
      <div class="name">{project?.name || media.title || media.game}</div>
      <div class="muted small"><span class="num">{duration(dur)}</span>{project ? ', avec votre montage' : ', clip entier'}</div>
    </div>
  </div>

  <div class="presets">
    {#each groups as g}
      <h3>{g}</h3>
      <div class="list" role="radiogroup" aria-label={g}>
        {#each presets.filter((p) => p.group === g) as p (p.id)}
          <button role="radio" aria-checked={selectedId === p.id} class="preset" class:on={selectedId === p.id} onclick={() => (selectedId = p.id)}>
            <span class="radio"></span>
            <span class="pn">{p.name}</span>
            <span class="pd faint">{describe(p)}</span>
          </button>
        {/each}
      </div>
    {/each}
  </div>

  <div class="options">
    {#if isReframe && !audioOnly}
      <div class="opt">
        <span>Cadrage</span>
        <Segmented bind:value={crop} size="sm" label="Cadrage" options={[
          { value: 'center', label: 'Centré' }, ...(project?.vertical?.cropX?.length ? [{ value: 'manual', label: 'Suivre l\'action' }] : []),
          { value: 'blurBackground', label: 'Fond flouté' }, ...(isVertical ? [{ value: 'webcamTop', label: 'Webcam en haut' }] : [])]} />
      </div>
    {/if}
    {#if !anim}
      <div class="opt">
        <span>Son</span>
        <Segmented bind:value={audioTracks} size="sm" label="Son" options={audioOnly
          ? [{ value: 'mix', label: 'Mixé' }, { value: 'all', label: 'Pistes séparées' }]
          : [{ value: 'mix', label: 'Mixé' }, { value: 'all', label: 'Toutes les pistes' }, { value: 'none', label: 'Aucun' }]} />
      </div>
    {/if}
    {#if !audioOnly && !anim}
      <div class="opt">
        <span>Taille maximale</span>
        <div class="size">
          <Segmented bind:value={targetMb} size="sm" label="Taille maximale" options={[
            { value: 0, label: 'Libre' }, { value: 10, label: '10 Mo' }, { value: 25, label: '25 Mo' }, { value: 50, label: '50 Mo' },
            { value: 100, label: '100 Mo' }, { value: 500, label: '500 Mo' }, { value: -1, label: 'Autre' }]} />
          {#if targetMb === -1}<input class="num mb" type="number" min="1" max="4000" bind:value={customMb} aria-label="Taille en Mo" /><span class="faint">Mo</span>{/if}
        </div>
      </div>
      <div class="opt">
        <span>Images par seconde</span>
        <Segmented bind:value={fps} size="sm" label="Images par seconde" options={[{ value: 0, label: 'Source' }, { value: 30, label: '30' }, { value: 60, label: '60' }]} />
      </div>
      <div class="opt">
        <span>Accélération matérielle</span>
        <Toggle bind:checked={useHardware} label="Accélération matérielle" />
      </div>
    {/if}
  </div>

  {#snippet footer()}
    <div class="est" aria-live="polite">
      {#if estimate}
        <span class="num big" class:dim={estimating}>{preset.targetSizeMb ? '≤ ' : '≈ '}{bytes(estimate.bytes)}</span>
        <span class="faint small">{#if !audioOnly}<span class="num">{estimate.width}×{estimate.height}{anim ? '' : `, ${estimate.fps} i/s`}</span>{/if}{#if estimate.encoder && !audioOnly && !anim}, {estimate.encoder.includes('nvenc') ? 'NVENC' : estimate.encoder.includes('amf') ? 'AMF' : estimate.encoder.includes('qsv') ? 'Quick Sync' : 'processeur'}{/if}</span>
      {:else}<span class="faint">Estimation…</span>{/if}
    </div>
    <Button variant="ghost" icon={Save} title="Enregistrer ces réglages comme préréglage" onclick={saveAsPreset} />
    <Button variant="primary" icon={Upload} busy={busy} onclick={run}>Exporter</Button>
  {/snippet}
  {#if estimate?.warning}
    <p class="warn"><TriangleAlert size={14} /> {estimate.warning}</p>
  {/if}
</Modal>

<style>
  .src { display: flex; align-items: center; gap: 12px; padding-bottom: 16px; border-bottom: 1px solid var(--line); }
  .src img { width: 96px; aspect-ratio: 16/9; object-fit: cover; border-radius: var(--r-sm); }
  .name { font-weight: 600; }
  .small { font-size: 12px; }
  .presets h3 { font-size: 12px; font-weight: 500; color: var(--text-2); margin: 18px 0 6px; }
  .list { display: flex; flex-direction: column; border: 1px solid var(--line); border-radius: var(--r-lg); overflow: hidden; }
  .preset { display: grid; grid-template-columns: 16px 1fr auto; align-items: center; gap: 10px; height: 38px; padding: 0 12px; text-align: left; border-top: 1px solid var(--line); background: var(--surface); transition: background var(--t-fast) var(--ease); }
  .preset:first-child { border-top: 0; }
  .preset:hover { background: var(--raised); }
  .preset.on { background: var(--raised); }
  .radio { width: 14px; height: 14px; border-radius: 50%; box-shadow: inset 0 0 0 1.5px var(--line-strong); }
  .on .radio { box-shadow: inset 0 0 0 4px var(--accent); }
  .pn { font-weight: 500; }
  .pd { font-size: 12px; }
  .options { position: sticky; bottom: -20px; display: flex; flex-direction: column; gap: 12px; margin: 20px -20px -20px; padding: 14px 20px 16px; border-top: 1px solid var(--line); background: var(--surface); }
  .options:empty { display: none; }
  .opt { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
  .opt > span { color: var(--text-2); }
  .size { display: flex; align-items: center; gap: 6px; }
  .mb { width: 64px; height: 26px; padding: 0 6px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; }
  .framing { display: flex; justify-content: center; flex: none; }
  .out { position: relative; height: 96px; aspect-ratio: var(--a); border-radius: var(--r); overflow: hidden; background: #000; box-shadow: 0 0 0 1px var(--line-strong); }
  .out img { position: absolute; }
  .cover { inset: 0; width: 100%; height: 100%; object-fit: cover; }
  .bg { inset: -10%; width: 120%; height: 120%; object-fit: cover; filter: blur(10px) brightness(0.86); }
  .fg { left: 0; right: 0; top: 50%; width: 100%; transform: translateY(-50%); }
  .est { flex: 1; display: flex; align-items: baseline; gap: 10px; }
  .big { font-size: 16px; font-weight: 500; transition: opacity var(--t-fast); }
  .dim { opacity: 0.5; }
  .warn { display: flex; gap: 8px; align-items: flex-start; color: var(--warn); font-size: 12px; margin-top: 14px; line-height: 1.5; }
</style>
