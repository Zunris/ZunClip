<script lang="ts">
  import { app } from './lib/app.svelte';
  import TitleBar from './components/TitleBar.svelte';
  import NavRail from './components/NavRail.svelte';
  import Toasts from './components/Toasts.svelte';
  import ExportDone from './components/ExportDone.svelte';
  import ShareDialog from './components/ShareDialog.svelte';
  import Library from './screens/Library.svelte';
  import Editor from './screens/Editor.svelte';
  import Settings from './screens/Settings.svelte';
  import ExportSheet from './components/ExportSheet.svelte';
  import Button from './components/ui/Button.svelte';

  app.init();
</script>

{#if app.loadError}
  <div class="fatal">
    <h1>L'interface n'a pas pu se connecter au moteur</h1>
    <p class="muted">{app.loadError}</p>
    <Button variant="secondary" onclick={() => location.reload()}>Réessayer</Button>
  </div>
{:else if !app.ready}
  <div class="boot" aria-busy="true"></div>
{:else}
  <div class="shell">
    <TitleBar />
    <NavRail />
    <main>
      {#if app.screen === 'bibliotheque'}
        <Library />
      {:else if app.screen === 'editeur' && app.editing}
        {#key app.editing.id}<Editor media={app.editing} />{/key}
      {:else if app.screen === 'reglages'}
        <Settings />
      {/if}
    </main>
  </div>
{/if}

{#if app.shareFor}
  <ShareDialog media={app.shareFor.media} project={app.shareFor.project} onclose={() => (app.shareFor = null)} />
{/if}
{#if app.exportFor}
  <ExportSheet media={app.exportFor.media} project={app.exportFor.project} onclose={() => (app.exportFor = null)} />
{/if}

<ExportDone />
<Toasts />

<style>
  .shell { display: grid; grid-template-columns: 72px minmax(0, 1fr); grid-template-rows: 56px minmax(0, 1fr); height: 100%; background: var(--bg); }
  main { grid-column: 2; grid-row: 2; margin: 0 12px 12px 0; border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); min-width: 0; min-height: 0; overflow: hidden; display: flex; flex-direction: column; }
  .boot { height: 100%; background: var(--bg); }
  .fatal { height: 100%; display: grid; place-content: center; gap: 12px; text-align: center; padding: 40px; }
</style>
