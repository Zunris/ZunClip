<script lang="ts">
  import { app } from '../lib/app.svelte';
  import Capture from './settings/Capture.svelte';
  import Video from './settings/Video.svelte';
  import Buffer from './settings/Buffer.svelte';
  import Audio from './settings/Audio.svelte';
  import Hotkeys from './settings/Hotkeys.svelte';
  import Games from './settings/Games.svelte';
  import LibrarySettings from './settings/LibrarySettings.svelte';
  import General from './settings/General.svelte';
  import Integrations from './settings/Integrations.svelte';
  import About from './settings/About.svelte';
  import Button from '../components/ui/Button.svelte';
  import { Check, Monitor, Film, History, AudioLines, Keyboard, Gamepad2, FolderOpen, SlidersHorizontal, Plug, Info, TriangleAlert } from '@lucide/svelte';

  const sections = [
    { id: 'capture', label: 'Capture', icon: Monitor, c: Capture },
    { id: 'video', label: 'Vidéo', icon: Film, c: Video },
    { id: 'buffer', label: 'Replay buffer', icon: History, c: Buffer },
    { id: 'audio', label: 'Audio', icon: AudioLines, c: Audio },
    { id: 'raccourcis', label: 'Raccourcis', icon: Keyboard, c: Hotkeys },
    { id: 'jeux', label: 'Jeux et profils', icon: Gamepad2, c: Games },
    { id: 'bibliotheque', label: 'Bibliothèque', icon: FolderOpen, c: LibrarySettings },
    { id: 'general', label: 'Général', icon: SlidersHorizontal, c: General },
    { id: 'integrations', label: 'Intégrations', icon: Plug, c: Integrations },
    { id: 'apropos', label: 'À propos', icon: Info, c: About },
  ];
  const current = $derived(sections.find((s) => s.id === app.settingsSection) ?? sections[0]);
  const conflicts = $derived(app.state?.conflicts ?? []);

  let justSaved = $state(false), t = 0;
  async function save() {
    if (await app.saveConfig()) { justSaved = true; clearTimeout(t); t = window.setTimeout(() => (justSaved = false), 2500); }
  }
  function key(e: KeyboardEvent) {
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') { e.preventDefault(); (document.activeElement as HTMLElement | null)?.blur?.(); if (app.dirty) save(); }
  }
</script>

<svelte:window onkeydown={key} />

<div class="settings">
  <nav aria-label="Sections des paramètres">
    {#each sections as s}
      {@const Icon = s.icon}
      <button class:on={current.id === s.id} onclick={() => (app.settingsSection = s.id)}>
        <Icon size={16} strokeWidth={1.6} />
        <span>{s.label}</span>
        {#if s.id === 'raccourcis' && conflicts.length}<span class="warn" title="Raccourcis en conflit"><TriangleAlert size={13} /></span>{/if}
      </button>
    {/each}
  </nav>
  <section class="page">
    <div class="scroll">
      <div class="inner">
        {#key current.id}
          {@const C = current.c}
          <h2 class="title">{current.label}</h2>
          <C />
        {/key}
      </div>
    </div>
    <footer class="savebar" class:dirty={app.dirty}>
      <span class="status" role="status">
        {#if app.dirty}<span class="dot"></span>Modifications non enregistrées
        {:else if justSaved}<Check size={15} strokeWidth={2} class="ok" />Réglages enregistrés
        {:else}Tous les réglages sont enregistrés{/if}
      </span>
      <span class="sp"></span>
      {#if app.dirty}<Button variant="ghost" onclick={() => app.discard()} disabled={app.saving}>Annuler</Button>{/if}
      <Button variant="primary" onclick={save} disabled={!app.dirty} busy={app.saving} title="Enregistrer (Ctrl+S)">Enregistrer</Button>
    </footer>
  </section>
</div>

<style>
  .settings { display: grid; grid-template-columns: 220px 1fr; height: 100%; min-height: 0; }
  nav { border-right: 1px solid var(--line); background: var(--surface); padding: 8px; display: flex; flex-direction: column; gap: 2px; overflow: auto; }
  nav h1 { padding: 4px 10px 16px; }
  nav button { display: flex; align-items: center; gap: 10px; height: 34px; padding: 0 10px; border-radius: var(--r); color: var(--text-2); text-align: left; transition: background var(--t-fast) var(--ease), color var(--t-fast) var(--ease); }
  nav button:hover { background: var(--raised); color: var(--text); }
  nav button.on { background: var(--hover); color: var(--text); }
  nav span { flex: 1; }
  .warn { flex: none; color: var(--warn); display: grid; }
  .page { display: flex; flex-direction: column; min-width: 0; min-height: 0; }
  .scroll { flex: 1; overflow: auto; min-height: 0; }
  .savebar { flex: none; display: flex; align-items: center; gap: 8px; height: 60px; padding: 0 24px 0 40px; border-top: 1px solid var(--line); background: var(--surface); }
  .status { display: flex; align-items: center; gap: 8px; font-size: 13px; color: var(--text-2); }
  .dirty .status { color: var(--text); }
  .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--warn); }
  .status :global(.ok) { color: var(--accent); }
  .sp { flex: 1; }
  .inner { max-width: 820px; padding: 28px 40px 64px; }
  .title { font-size: 18px; margin-bottom: 8px; }
</style>
