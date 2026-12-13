<script lang="ts">
  // Résumé de stockage : taille d'un clip, mémoire du buffer, espace disque (clips / reste du PC / libre),
  // nombre de clips possibles et dossier de stockage.
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import { bytes } from '../lib/format';
  import type { Usage } from '../lib/types';
  import { bytesPerSecond } from '../lib/estimate';
  import Button from './ui/Button.svelte';
  import { FolderOpen } from '@lucide/svelte';

  const c = $derived(app.config);
  let usage = $state<Usage | null>(null);
  $effect(() => { void app.libraryVersion; void c.library.rootFolder; call<Usage>('biblio.usage').then((u) => (usage = u)).catch(() => {}); });

  const perSecond = $derived(bytesPerSecond(app.state!, c));
  const clipSeconds = $derived(c.buffer.defaultClipSeconds || c.buffer.durationSeconds);
  const clipBytes = $derived(perSecond * (clipSeconds + c.buffer.saveAfterSeconds));
  const bufferBytes = $derived(perSecond * (c.buffer.durationSeconds + c.video.gopSeconds));
  const ram = $derived((app.state?.memoryGb ?? 16) * 1e9);
  const ramLevel = $derived(c.buffer.storage !== 'ram' ? null : bufferBytes < ram * 0.05 ? 'Faible' : bufferBytes < ram * 0.15 ? 'Moyenne' : 'Élevée');

  const disk = $derived(usage && usage.disk > 0 ? usage.disk : 0);
  const clipsPct = $derived(disk ? Math.min(100, (usage!.total / disk) * 100) : 0);
  const otherPct = $derived(disk ? Math.max(0, Math.min(100 - clipsPct, ((disk - usage!.free - usage!.total) / disk) * 100)) : 0);
  const usedPct = $derived(Math.round(clipsPct + otherPct));
  const possible = $derived(usage && clipBytes > 0 ? Math.floor(usage.free / clipBytes) : 0);
  const nf = new Intl.NumberFormat('fr-FR');
  const human = (s: number) => (s < 60 ? `${s} s` : s % 60 ? `${Math.floor(s / 60)} min ${s % 60} s` : `${s / 60} min`);

  async function pick() {
    const d = await call<string | null>('dialogue.dossier', { titre: 'Dossier des clips' });
    if (d) { c.library.rootFolder = d; app.markDirty(); app.libraryVersion++; }
  }
</script>

<section class="disk" aria-label="Stockage des clips">
  <div class="facts">
    <div><span class="faint">Taille estimée d'un clip</span><strong class="num">{bytes(clipBytes)}</strong><span class="faint small">pour {human(clipSeconds + c.buffer.saveAfterSeconds)}</span></div>
    {#if ramLevel}
      <div><span class="faint">Utilisation de la RAM</span><strong class:ok={ramLevel === 'Faible'} class:mid={ramLevel === 'Moyenne'} class:high={ramLevel === 'Élevée'}>{ramLevel}</strong><span class="faint small num">{bytes(bufferBytes)} pour le buffer</span></div>
    {:else}
      <div><span class="faint">Buffer sur le disque</span><strong class="num">{bytes(bufferBytes)}</strong><span class="faint small">fichiers temporaires</span></div>
    {/if}
    <div><span class="faint">Clips possibles</span><strong class="num">{usage ? nf.format(possible) : '…'}</strong><span class="faint small">avec l'espace libre</span></div>
  </div>

  {#if usage && disk}
    <div class="space">
      <div class="line"><span><strong class="num">{bytes(usage.free)}</strong> <span class="faint">libres sur {bytes(disk)}</span></span><span class="faint num">{usedPct} % utilisés</span></div>
      <div class="bar" role="img" aria-label="Clips {bytes(usage.total)}, reste du PC, espace libre {bytes(usage.free)}">
        <span class="clips" style:width="{clipsPct}%"></span><span class="other" style:width="{otherPct}%"></span>
      </div>
      <div class="legend">
        <span><i class="clips"></i>ZunClip : <strong class="num">{bytes(usage.total)}</strong> ({nf.format(usage.count)} clip{usage.count > 1 ? 's' : ''})</span>
        <span><i class="other"></i>Reste du PC : <strong class="num">{bytes(Math.max(0, disk - usage.free - usage.total))}</strong></span>
      </div>
    </div>
  {/if}

  <div class="where">
    <div><span class="faint small">Emplacement du stockage</span><button class="path" onclick={() => call('biblio.dossier')} title="Ouvrir le dossier">{c.library.rootFolder}</button></div>
    <Button size="sm" icon={FolderOpen} onclick={pick}>Changer l'emplacement</Button>
  </div>
</section>

<style>
  .disk { display: flex; flex-direction: column; gap: 16px; padding: 16px; margin: 4px 0 8px; border-radius: var(--r-lg); background: var(--surface); border: 1px solid var(--line); }
  .facts { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; }
  .facts > div { display: flex; flex-direction: column; gap: 2px; }
  .facts .faint { font-size: 12px; }
  .facts strong { font-size: 18px; font-weight: 600; }
  .small { font-size: 11.5px; }
  .ok { color: var(--accent); }
  .mid { color: var(--warn); }
  .high { color: var(--rec); }
  .space { display: flex; flex-direction: column; gap: 8px; }
  .line { display: flex; justify-content: space-between; align-items: baseline; font-size: 13px; }
  .bar { display: flex; height: 10px; border-radius: 5px; overflow: hidden; background: var(--line-strong); }
  .bar span { height: 100%; transition: width 400ms var(--ease); }
  .clips { background: var(--accent); }
  .other { background: #4a9eff; }
  .legend { display: flex; flex-wrap: wrap; gap: 6px 18px; font-size: 12.5px; color: var(--text-2); }
  .legend i { display: inline-block; width: 9px; height: 9px; border-radius: 2px; margin-right: 6px; vertical-align: -1px; }
  .where { display: flex; justify-content: space-between; align-items: center; gap: 12px; padding-top: 12px; border-top: 1px solid var(--line); }
  .where > div { display: flex; flex-direction: column; gap: 2px; min-width: 0; }
  .path { text-align: left; font-weight: 500; color: var(--text); text-decoration: underline; text-decoration-color: var(--line-strong); text-underline-offset: 3px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; max-width: 460px; }
  .path:hover { text-decoration-color: var(--text); }
  @media (max-width: 760px) { .facts { grid-template-columns: 1fr; } }
</style>
