<script lang="ts">
  // Carte affichée quand un export (compression, format vertical…) se termine :
  // on la glisse directement dans Discord ou un dossier, sans aller chercher le fichier.
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import { bytes } from '../lib/format';
  import { fileDrag } from '../lib/drag';
  import { CircleCheck, Copy, FolderOpen, X, Film, GripVertical, Check } from '@lucide/svelte';
  import { fly } from 'svelte/transition';
  import { PLATFORMS, type Platform } from './ShareDialog.svelte';

  const share = $derived(app.doneShare ? PLATFORMS[app.doneShare as Platform] : null);

  const j = $derived(app.doneExport);
  const file = $derived(j?.outputs[0] ?? '');
  const name = $derived(file.split(/[\\/]/).pop() ?? '');
  const extra = $derived(j ? j.outputs.length - 1 : 0);
  let copied = $state(false);

  async function copy() {
    if (!j) return;
    try { await call('fichier.copier', { fichiers: j.outputs }); copied = true; setTimeout(() => (copied = false), 1600); }
    catch (e: any) { app.toast('error', e.message); }
  }
</script>

{#if j}
  {#key j.id}
    <div class="done" role="dialog" aria-label="Export terminé" transition:fly={{ y: 12, duration: 200 }}>
      <header>
        <CircleCheck size={16} strokeWidth={2} class="ok" />
        <span>Export terminé</span>
        <button class="x" onclick={() => { app.doneExport = null; app.doneShare = null; }} aria-label="Fermer"><X size={15} /></button>
      </header>

      <div class="file" use:fileDrag={() => ({ fichiers: j.outputs })} title="Glisse ce fichier dans Discord, un dossier ou un navigateur">
        <span class="grip"><GripVertical size={16} /></span>
        <span class="tile"><Film size={20} strokeWidth={1.6} /></span>
        <span class="info">
          <span class="name" title={name}>{name}</span>
          <span class="meta num">{bytes(j.bytes)}, {j.preset}{extra > 0 ? `, ${extra + 1} fichiers` : ''}</span>
        </span>
      </div>
      {#if share && app.doneShare === 'discord'}
        <p class="hint">Déjà copié : colle-le (Ctrl+V) dans ta conversation Discord, ou glisse-le.</p>
      {:else if share}
        <p class="hint">Ouvre {share.name}, puis glisse ce fichier dans la page d'envoi.</p>
      {:else}
        <p class="hint">Glisse-le directement dans Discord, ou :</p>
      {/if}
      {#if share}
        <button class="open" style:--brand="#{share.icon.hex === '000000' ? '2b2d31' : share.icon.hex}" onclick={() => call('partage.ouvrir', { plateforme: app.doneShare })}>
          <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true"><path d={share.icon.path} fill="currentColor" /></svg>
          Ouvrir {share.name}
        </button>
      {/if}

      <div class="actions">
        <button onclick={copy}>{#if copied}<Check size={15} strokeWidth={2} /> Copié{:else}<Copy size={15} strokeWidth={1.8} /> Copier{/if}</button>
        <button onclick={() => call('export.ouvrir', { fichier: file })}><FolderOpen size={15} strokeWidth={1.8} /> Dossier</button>
      </div>
    </div>
  {/key}
{/if}

<style>
  .done { position: fixed; right: 16px; bottom: 16px; z-index: 55; width: 340px; padding: 12px; border-radius: var(--r-lg); background: var(--raised); border: 1px solid var(--line-strong); box-shadow: 0 14px 34px rgba(0, 0, 0, 0.45); display: flex; flex-direction: column; gap: 10px; }
  header { display: flex; align-items: center; gap: 8px; font-weight: 600; }
  header :global(.ok) { color: var(--accent); }
  .x { margin-left: auto; width: 26px; height: 26px; display: grid; place-items: center; border-radius: var(--r); color: var(--text-3); }
  .x:hover { background: var(--hover); color: var(--text); }
  .file { display: flex; align-items: center; gap: 10px; padding: 10px; border-radius: var(--r); background: var(--bg); border: 1px dashed var(--line-strong); cursor: grab; user-select: none; transition: border-color var(--t-fast) var(--ease), background var(--t-fast) var(--ease); }
  .file:hover { border-color: var(--accent); }
  .file:global(.dragging) { cursor: grabbing; opacity: 0.6; }
  .grip { color: var(--text-3); display: grid; }
  .tile { width: 40px; height: 40px; border-radius: var(--r); display: grid; place-items: center; background: color-mix(in srgb, var(--accent) 14%, transparent); color: var(--accent); flex: none; }
  .info { display: flex; flex-direction: column; min-width: 0; }
  .name { font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .meta { font-size: 12px; color: var(--text-2); }
  .hint { font-size: 12px; color: var(--text-2); margin: 0; }
  .open { height: 38px; display: flex; align-items: center; justify-content: center; gap: 8px; border-radius: var(--r); background: var(--brand); color: #fff; font-weight: 600; }
  .open:hover { filter: brightness(1.08); }
  .actions { display: grid; grid-template-columns: 1fr 1fr; gap: 8px; }
  .actions button { height: 34px; display: flex; align-items: center; justify-content: center; gap: 7px; border-radius: var(--r); background: var(--surface); border: 1px solid var(--line); font-weight: 500; }
  .actions button:hover { background: var(--hover); border-color: var(--line-strong); }
</style>
