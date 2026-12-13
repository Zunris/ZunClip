<script lang="ts">
  // Barre latérale : icônes (nom au survol), jauge d'espace disque en bas, paramètres.
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import { bytes } from '../lib/format';
  import type { Usage } from '../lib/types';
  import { Clapperboard, Scissors, Settings, FolderOpen } from '@lucide/svelte';

  function go(id: 'bibliotheque' | 'editeur' | 'reglages') {
    if (id === 'editeur' && !app.editing) { app.toast('info', 'Ouvre un clip pour le monter : double-clic ou menu ⋮ → Monter.'); return; }
    if (app.screen === 'reglages' && id !== 'reglages' && app.dirty)
      app.toast('warning', 'Des réglages ne sont pas enregistrés.', { label: 'Enregistrer', run: () => app.saveConfig().then((ok) => ok && app.toast('success', 'Réglages enregistrés.')) });
    app.screen = id;
  }
  let usage = $state<Usage | null>(null);
  $effect(() => { void app.libraryVersion; call<Usage>('biblio.usage').then((u) => (usage = u)).catch(() => {}); });
  // Jauge : espace occupé par les clips par rapport à la limite choisie (ou à l'espace disponible)
  const limit = $derived(app.config.library.maxSizeGb > 0 ? app.config.library.maxSizeGb * 1e9 : usage ? usage.total + usage.free : 1);
  const frac = $derived(usage ? Math.min(1, usage.total / Math.max(1, limit)) : 0);
  const R = 15, C = 2 * Math.PI * R;
</script>

<nav class="rail" aria-label="Navigation">
  <button class="item" class:on={app.screen === 'bibliotheque'} onclick={() => go('bibliotheque')} title="Clips" aria-label="Clips" aria-current={app.screen === 'bibliotheque' ? 'page' : undefined}>
    <Clapperboard size={21} strokeWidth={1.6} />
  </button>
  <button class="item" class:on={app.screen === 'editeur'} class:dim={!app.editing} onclick={() => go('editeur')} title="Éditeur" aria-label="Éditeur" aria-current={app.screen === 'editeur' ? 'page' : undefined}>
    <Scissors size={21} strokeWidth={1.6} />
  </button>
  <button class="item" onclick={() => call('biblio.dossier')} title="Ouvrir le dossier des clips" aria-label="Ouvrir le dossier des clips">
    <FolderOpen size={21} strokeWidth={1.6} />
  </button>
  <div class="spacer"></div>
  {#if usage}
    <button class="disk" onclick={() => app.openSettings('bibliotheque')} title="Espace utilisé par les clips. Cliquer pour régler le nettoyage automatique.">
      <svg width="36" height="36" viewBox="0 0 36 36">
        <circle cx="18" cy="18" r={R} fill="none" stroke="var(--line-strong)" stroke-width="3" />
        <circle cx="18" cy="18" r={R} fill="none" stroke={frac > 0.9 ? 'var(--warn)' : 'var(--accent)'} stroke-width="3" stroke-linecap="round"
          stroke-dasharray={C} stroke-dashoffset={C * (1 - frac)} transform="rotate(-90 18 18)" />
      </svg>
      <span class="num">{bytes(usage.total)}</span>
      <span class="num faint">{app.config.library.maxSizeGb > 0 ? `/ ${app.config.library.maxSizeGb} Go` : `/ ${bytes(usage.free)}`}</span>
    </button>
  {/if}
  <button class="item" class:on={app.screen === 'reglages'} onclick={() => go('reglages')} title="Paramètres" aria-label="Paramètres" aria-current={app.screen === 'reglages' ? 'page' : undefined}>
    <Settings size={21} strokeWidth={1.6} />
    {#if app.dirty}<span class="pending" title="Réglages non enregistrés"></span>{/if}
  </button>
</nav>

<style>
  .rail { grid-column: 1; grid-row: 2; display: flex; flex-direction: column; align-items: center; gap: 6px; padding: 8px 0 12px; background: var(--bg); }
  .item { position: relative; width: 48px; height: 48px; display: grid; place-items: center; border-radius: 50%; color: var(--text-3); transition: color var(--t-fast) var(--ease), background var(--t-fast) var(--ease); }
  .item:hover { color: var(--text); background: var(--surface); }
  .item.on { color: var(--text); background: var(--raised); }
  .item.dim { opacity: 0.5; }
  .spacer { flex: 1; }
  .pending { position: absolute; top: 10px; right: 10px; width: 8px; height: 8px; border-radius: 50%; background: var(--warn); box-shadow: 0 0 0 2px var(--bg); }
  .disk { display: flex; flex-direction: column; align-items: center; gap: 2px; padding: 6px 2px; border-radius: var(--r); font-size: 11px; line-height: 1.25; margin-bottom: 6px; color: var(--text-2); }
  .disk:hover { background: var(--surface); }
  .disk svg { margin-bottom: 4px; }
  .disk svg circle:last-child { transition: stroke-dashoffset 600ms var(--ease); }
</style>
