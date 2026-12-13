<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { call, on } from '../lib/bridge';
  import Modal from './ui/Modal.svelte';
  import Button from './ui/Button.svelte';
  import Toggle from './ui/Toggle.svelte';
  import { FolderOpen } from '@lucide/svelte';

  let { onclose }: { onclose: () => void } = $props();
  let sources = $state<{ name: string; path: string }[]>([]);
  let copy = $state(false);
  let busy = $state(false);
  let progress = $state<{ done: number; total: number } | null>(null);

  call('biblio.sources-import').then((s) => (sources = s));
  const off = on('import', (d) => (progress = d));
  $effect(() => off);

  async function run(dossier: string | null) {
    busy = true;
    const n = await app.run<number>('biblio.importer', { dossier, copier: copy });
    busy = false;
    if (n != null) { app.toast('success', n ? `${n} fichier${n > 1 ? 's' : ''} importé${n > 1 ? 's' : ''}` : 'Aucun nouveau fichier à importer'); onclose(); }
  }
</script>

<Modal title="Importer des clips" {onclose} width="520px">
  <p class="muted intro">Les vidéos et captures d'un autre logiciel apparaissent dans la bibliothèque. Par défaut elles restent à leur place et ne sont jamais supprimées.</p>
  {#if sources.length}
    <h3>Dossiers trouvés sur ce PC</h3>
    <ul>
      {#each sources as s}
        <li>
          <div class="src"><span class="name">{s.name}</span><span class="path faint">{s.path}</span></div>
          <Button size="sm" disabled={busy} onclick={() => run(s.path)}>Importer</Button>
        </li>
      {/each}
    </ul>
  {/if}
  <div class="opt">
    <div><div class="label">Copier dans la bibliothèque</div><div class="hint muted">Utile si vous comptez désinstaller l'autre logiciel.</div></div>
    <Toggle bind:checked={copy} label="Copier dans la bibliothèque" />
  </div>
  {#if busy && progress}<p class="num muted">{progress.done} / {progress.total}</p>{/if}
  {#snippet footer()}
    <Button variant="ghost" onclick={onclose}>Fermer</Button>
    <Button icon={FolderOpen} busy={busy} onclick={() => run(null)}>Choisir un autre dossier</Button>
  {/snippet}
</Modal>

<style>
  .intro { margin-bottom: 16px; line-height: 1.6; }
  h3 { font-size: 12px; font-weight: 500; color: var(--text-2); margin-bottom: 8px; }
  ul { list-style: none; margin: 0 0 16px; padding: 0; border: 1px solid var(--line); border-radius: var(--r-lg); }
  li { display: flex; align-items: center; gap: 12px; padding: 10px 12px; border-top: 1px solid var(--line); }
  li:first-child { border-top: 0; }
  .src { flex: 1; min-width: 0; display: flex; flex-direction: column; }
  .name { font-weight: 500; }
  .path { font-size: 12px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .opt { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding-top: 4px; }
  .label { font-weight: 500; }
  .hint { font-size: 12px; }
</style>
