<script lang="ts">
  // File d'export : bouton dans le deck (anneau de progression) + panneau listant les exports.
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import { bytes, duration } from '../lib/format';
  import { fileDrag } from '../lib/drag';
  import { Upload, X, FolderOpen, Check, TriangleAlert } from '@lucide/svelte';
  import { fly } from 'svelte/transition';

  let { down = false }: { down?: boolean } = $props();
  let open = $state(false);
  const active = $derived(app.jobs.filter((j) => j.status === 'EnCours' || j.status === 'EnAttente'));
  const progress = $derived(active.length ? active.reduce((a, j) => a + j.progress, 0) / active.length : 0);
  const unseen = $derived(app.jobs.some((j) => j.status === 'Echec'));
  const C = 2 * Math.PI * 9;
</script>

{#if app.jobs.length}
  <div class="wrap">
    <button class="btn" onclick={() => (open = !open)} title="Exports" aria-label="Exports" aria-expanded={open}>
      {#if active.length}
        <svg width="22" height="22" viewBox="0 0 22 22" class="ring">
          <circle cx="11" cy="11" r="9" fill="none" stroke="var(--line-strong)" stroke-width="2" />
          <circle cx="11" cy="11" r="9" fill="none" stroke="var(--accent)" stroke-width="2" stroke-dasharray={C} stroke-dashoffset={C * (1 - progress)} transform="rotate(-90 11 11)" stroke-linecap="round" />
        </svg>
      {:else}
        <Upload size={18} strokeWidth={1.6} />
        {#if unseen}<span class="badge"></span>{/if}
      {/if}
    </button>
    {#if open}
      <div class="panel" class:down transition:fly={{ y: down ? -6 : 6, duration: 160 }}>
        <header>
          <h3>Exports</h3>
          <button class="link" onclick={async () => { await call('export.nettoyer'); app.jobs = app.jobs.filter((j) => j.status === 'EnCours' || j.status === 'EnAttente'); }}>Effacer les terminés</button>
        </header>
        <ul>
          {#each [...app.jobs].reverse() as j (j.id)}
            <li class:draggable={j.status === 'Termine' && j.outputs.length > 0}
              use:fileDrag={() => (j.status === 'Termine' && j.outputs.length ? { fichiers: j.outputs } : null)}>
              <div class="top">
                <span class="title">{j.title}</span>
                {#if j.status === 'EnCours' || j.status === 'EnAttente'}
                  <button class="icon" title="Annuler" aria-label="Annuler" onclick={() => call('export.annuler', { id: j.id })}><X size={14} /></button>
                {:else if j.status === 'Termine' && j.outputs[0]}
                  <button class="icon" title="Afficher dans l'Explorateur" aria-label="Afficher dans l'Explorateur" onclick={() => call('export.ouvrir', { fichier: j.outputs[0] })}><FolderOpen size={14} /></button>
                {/if}
              </div>
              <div class="meta muted">
                <span>{j.preset}</span>
                {#if j.status === 'EnCours'}<span class="num">{Math.round(j.progress * 100)} %{j.remaining ? `, encore ${duration(j.remaining)}` : ''}</span>
                {:else if j.status === 'EnAttente'}<span>En attente</span>
                {:else if j.status === 'Termine'}<span class="ok"><Check size={12} /> <span class="num">{bytes(j.bytes)}</span></span>
                {:else if j.status === 'Annule'}<span>Annulé</span>
                {:else}<span class="err"><TriangleAlert size={12} /> Échec</span>{/if}
              </div>
              {#if j.status === 'EnCours'}<div class="bar"><div style:width="{j.progress * 100}%"></div></div>{/if}
              {#if j.error}<p class="error">{j.error}</p>{/if}
              {#if j.warning}<p class="warning">{j.warning}</p>{/if}
            </li>
          {/each}
        </ul>
      </div>
    {/if}
  </div>
{/if}

<style>
  .wrap { position: relative; }
  .panel.down { bottom: auto; top: 44px; }
  .btn { position: relative; width: 32px; height: 32px; border-radius: var(--r); display: grid; place-items: center; color: var(--text-2); }
  .btn:hover { background: var(--raised); color: var(--text); }
  .ring circle:last-child { transition: stroke-dashoffset 400ms linear; }
  .badge { position: absolute; top: 6px; right: 6px; width: 6px; height: 6px; border-radius: 50%; background: var(--rec); }
  .panel { position: absolute; right: 0; bottom: 44px; width: 360px; max-height: 420px; overflow: auto; background: var(--surface); border: 1px solid var(--line-strong); border-radius: var(--r-lg); z-index: 30; }
  header { display: flex; justify-content: space-between; align-items: center; padding: 12px 14px; border-bottom: 1px solid var(--line); }
  .link { color: var(--text-2); font-size: 12px; }
  .link:hover { color: var(--text); }
  ul { list-style: none; margin: 0; padding: 0; }
  li { padding: 12px 14px; border-top: 1px solid var(--line); }
  li:first-child { border-top: 0; }
  li.draggable { cursor: grab; }
  li.draggable:hover { background: var(--hover); }
  .top { display: flex; justify-content: space-between; gap: 8px; }
  .title { font-weight: 500; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .icon { width: 22px; height: 22px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-2); }
  .icon:hover { background: var(--raised); color: var(--text); }
  .meta { display: flex; justify-content: space-between; font-size: 12px; margin-top: 2px; }
  .ok { color: var(--accent); display: inline-flex; align-items: center; gap: 4px; }
  .err { color: var(--rec); display: inline-flex; align-items: center; gap: 4px; }
  .bar { height: 3px; border-radius: 2px; background: var(--bg); margin-top: 8px; overflow: hidden; }
  .bar div { height: 100%; background: var(--accent); transition: width 400ms linear; }
  .error { color: var(--rec); font-size: 12px; margin-top: 6px; }
  .warning { color: var(--warn); font-size: 12px; margin-top: 6px; }
</style>
