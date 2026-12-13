<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { call, on } from '../lib/bridge';
  import type { Media } from '../lib/types';
  import { bytes, duration, dayLabel, time, kindLabel } from '../lib/format';
  import Player from './Player.svelte';
  import Button from './ui/Button.svelte';
  import { ArrowLeft, ChevronLeft, ChevronRight, Scissors, Upload, Copy, FolderOpen, Star, Trash2, Share2, Pencil, X, Plus, LoaderCircle, RotateCcw } from '@lucide/svelte';
  import { fade } from 'svelte/transition';

  let { media, list, onclose, onchange, onnavigate }: {
    media: Media; list: Media[]; onclose: () => void; onchange: () => void; onnavigate: (m: Media) => void;
  } = $props();

  let title = $state('');
  let note = $state('');
  let tagInput = $state('');
  let renaming = $state(false);
  let fileName = $state('');
  let preparing = $state<number | null>(null);
  let localMedia = $state<Media | null>(null);
  const m = $derived(localMedia?.id === media.id ? localMedia : media);

  $effect(() => { title = media.title; note = media.note; renaming = false; localMedia = null; preparing = null; });

  const idx = $derived(list.findIndex((x) => x.id === media.id));
  const prev = $derived(idx > 0 ? list[idx - 1] : null);
  const next = $derived(idx >= 0 && idx < list.length - 1 ? list[idx + 1] : null);

  async function saveTitle() { if (title !== media.title) { await app.run('biblio.titre', { id: media.id, valeur: title }); onchange(); } }
  async function saveNote() { if (note !== media.note) { await app.run('biblio.note', { id: media.id, valeur: note }); onchange(); } }
  async function addTag() {
    const t = tagInput.trim();
    if (!t) return;
    tagInput = '';
    await app.run('biblio.etiquettes', { id: media.id, valeur: [...media.tags, t] });
    onchange();
  }
  async function removeTag(t: string) { await app.run('biblio.etiquettes', { id: media.id, valeur: media.tags.filter((x) => x !== t) }); onchange(); }
  async function rename() {
    const r = await app.run<string>('biblio.renommer', { id: media.id, nom: fileName });
    if (r) { renaming = false; onchange(); }
  }
  async function toTrash() {
    const id = media.id;
    await app.run('biblio.corbeille', { ids: [id] });
    app.toast('success', 'Mis à la corbeille', { label: 'Annuler', run: () => call('biblio.restaurer', { ids: [id] }).then(onchange) });
    if (next) onnavigate(next); else if (prev) onnavigate(prev); else onclose();
    onchange();
  }
  async function prepare() {
    preparing = 0;
    const off = on('apercu', (d) => { if (d.id === media.id) preparing = d.progress; });
    const r = await app.run<Media>('biblio.apercu', { id: media.id });
    off();
    preparing = null;
    if (r) localMedia = r;
  }
  async function share() {
    await app.run('partage.discord', { id: media.id, message: media.title }, 'Clip envoyé sur Discord');
  }
  function key(e: KeyboardEvent) {
    if ((e.target as HTMLElement).closest('input, textarea')) return;
    if (e.key === 'Escape') onclose();
    if (e.key === 'PageUp' && prev) onnavigate(prev);
    if (e.key === 'PageDown' && next) onnavigate(next);
    if (e.key === 'e' && m.kind !== 'capture') app.openEditor(m);
  }
</script>

<svelte:window onkeydown={key} />

<div class="viewer" transition:fade={{ duration: 150 }}>
  <header>
    <Button variant="ghost" icon={ArrowLeft} onclick={onclose}>Bibliothèque</Button>
    <div class="spacer"></div>
    <span class="pos num faint">{idx + 1} / {list.length}</span>
    <Button variant="ghost" icon={ChevronLeft} title="Précédent (Page préc.)" disabled={!prev} onclick={() => prev && onnavigate(prev)} />
    <Button variant="ghost" icon={ChevronRight} title="Suivant (Page suiv.)" disabled={!next} onclick={() => next && onnavigate(next)} />
  </header>

  <div class="body">
    <div class="stage">
      {#if m.kind === 'capture' && m.image}
        <img src={m.image} alt={m.title || 'Capture d\'écran'} />
      {:else if m.url}
        {#key m.url}<Player src={m.url} markers={m.markers} fps={m.fps || 60} />{/key}
      {:else}
        <div class="unplayable">
          {#if preparing !== null}
            <LoaderCircle size={20} class="spin" />
            <p>Préparation de l'aperçu… <span class="num">{Math.round(preparing * 100)} %</span></p>
          {:else}
            <p>Ce format ({m.ext.toUpperCase()}, {m.vcodec.toUpperCase()}) ne se lit pas directement dans le lecteur intégré.</p>
            <Button onclick={prepare}>Préparer un aperçu</Button>
            <p class="faint small">Une copie de lecture est créée dans le cache. Le fichier d'origine n'est pas modifié.</p>
          {/if}
        </div>
      {/if}
    </div>

    <aside class="info">
      <input class="title" bind:value={title} placeholder="Ajouter un titre" onblur={saveTitle} onkeydown={(e) => e.key === 'Enter' && (e.target as HTMLInputElement).blur()} spellcheck="false" aria-label="Titre" />
      <div class="sub muted">{m.game}, {dayLabel(m.created).toLowerCase()} à {time(m.created)}</div>

      {#if !m.trashed}
        <div class="primary-actions">
          {#if m.kind !== 'capture'}<Button variant="primary" icon={Scissors} onclick={() => app.openEditor(m)}>Monter</Button>{/if}
          {#if m.kind !== 'capture'}<Button icon={Share2} onclick={() => (app.shareFor = { media: m })}>Partager</Button>{/if}
          <Button icon={Upload} onclick={() => (app.exportFor = { media: m })}>Exporter</Button>
          <Button variant="ghost" icon={Star} title={m.favorite ? 'Retirer des favoris' : 'Ajouter aux favoris'} class={m.favorite ? 'fav' : ''}
            onclick={async () => { await call('biblio.favori', { id: m.id, valeur: !m.favorite }); onchange(); }} />
        </div>
      {:else}
        <div class="primary-actions">
          <Button variant="primary" icon={RotateCcw} onclick={async () => { await app.run('biblio.restaurer', { ids: [m.id] }); onchange(); onclose(); }}>Restaurer</Button>
        </div>
      {/if}

      <dl class="facts">
        <dt>Type</dt><dd>{kindLabel(m.kind)}</dd>
        {#if m.duration > 0}<dt>Durée</dt><dd class="num">{duration(m.duration)}</dd>{/if}
        {#if m.width}<dt>Image</dt><dd><span class="num">{m.width}×{m.height}</span>{#if m.fps}<span class="num">, {Math.round(m.fps)} i/s</span>{/if}{#if m.vcodec}, {m.vcodec.toUpperCase()}{/if}</dd>{/if}
        <dt>Taille</dt><dd class="num">{bytes(m.size)}</dd>
        {#if m.audio.length}<dt>Pistes audio</dt><dd class="tracks">{#each m.audio as a}<span>{a}</span>{/each}</dd>{/if}
        {#if m.markers.length}<dt>Marqueurs</dt><dd class="num">{m.markers.map((x) => duration(x)).join(', ')}</dd>{/if}
      </dl>

      <div class="block">
        <h3>Étiquettes</h3>
        <div class="tags">
          {#each m.tags as t}
            <span class="tag">{t}<button onclick={() => removeTag(t)} aria-label="Retirer {t}"><X size={11} /></button></span>
          {/each}
          <label class="tag-add"><Plus size={12} /><input bind:value={tagInput} placeholder="Ajouter" onkeydown={(e) => e.key === 'Enter' && addTag()} onblur={addTag} spellcheck="false" /></label>
        </div>
      </div>

      <div class="block">
        <h3>Note</h3>
        <textarea bind:value={note} rows="3" placeholder="Contexte, coéquipiers, idée de montage…" onblur={saveNote}></textarea>
      </div>

      <div class="block file">
        <h3>Fichier</h3>
        {#if renaming}
          <form class="rename" onsubmit={(e) => { e.preventDefault(); rename(); }}>
            <input bind:value={fileName} spellcheck="false" aria-label="Nouveau nom" />
            <Button size="sm" type="submit" variant="primary">Renommer</Button>
            <Button size="sm" variant="ghost" onclick={() => (renaming = false)}>Annuler</Button>
          </form>
        {:else}
          <p class="path" title={m.path}>{m.path}</p>
        {/if}
        <div class="file-actions">
          <Button size="sm" variant="ghost" icon={FolderOpen} onclick={() => call('biblio.explorer', { id: m.id })}>Afficher dans l'Explorateur</Button>
          <Button size="sm" variant="ghost" icon={Copy} onclick={() => app.run('biblio.copier', { ids: [m.id] }, 'Fichier copié dans le presse-papiers')}>Copier le fichier</Button>
          {#if !m.trashed}<Button size="sm" variant="ghost" icon={Pencil} onclick={() => { fileName = m.name; renaming = true; }}>Renommer le fichier</Button>{/if}
          {#if app.config.share.discordWebhookUrl && !m.trashed}<Button size="sm" variant="ghost" icon={Share2} onclick={share}>Envoyer sur Discord</Button>{/if}
          {#if !m.trashed}<Button size="sm" variant="ghost" icon={Trash2} class="danger-text" onclick={toTrash}>Mettre à la corbeille</Button>{/if}
        </div>
      </div>
    </aside>
  </div>
</div>

<style>
  .viewer { position: fixed; left: 72px; top: 56px; right: 12px; bottom: 12px; border: 1px solid var(--line); border-radius: var(--r-lg); overflow: hidden; z-index: 20; background: var(--bg); display: flex; flex-direction: column; }
  header { display: flex; align-items: center; gap: 4px; height: 52px; padding: 0 12px; border-bottom: 1px solid var(--line); }
  .spacer { flex: 1; }
  .pos { font-size: 12px; margin-right: 8px; }
  .body { flex: 1; min-height: 0; display: grid; grid-template-columns: 1fr 340px; }
  .stage { min-width: 0; min-height: 0; background: var(--stage); display: flex; flex-direction: column; }
  .stage img { flex: 1; min-height: 0; width: 100%; object-fit: contain; }
  .unplayable { flex: 1; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 12px; text-align: center; padding: 40px; color: var(--text-2); }
  .small { font-size: 12px; max-width: 340px; }
  .info { border-left: 1px solid var(--line); background: var(--surface); overflow: auto; padding: 20px; display: flex; flex-direction: column; gap: 16px; }
  .title { font-size: 18px; font-weight: 600; letter-spacing: -0.01em; background: none; border: 1px solid transparent; border-radius: var(--r); padding: 4px 6px; margin: -5px -7px 0; outline: none; color: var(--text); }
  .title:hover { border-color: var(--line); }
  .title:focus { border-color: var(--line-strong); background: var(--bg); }
  .title::placeholder { color: var(--text-3); }
  .sub { margin-top: -10px; font-size: 12px; }
  .primary-actions { display: flex; gap: 8px; }
  .primary-actions :global(.fav) { color: var(--accent); }
  .facts { display: grid; grid-template-columns: 96px 1fr; gap: 8px 12px; margin: 0; padding: 16px 0; border-top: 1px solid var(--line); border-bottom: 1px solid var(--line); }
  dt { color: var(--text-2); }
  dd { margin: 0; min-width: 0; }
  .tracks { display: flex; flex-wrap: wrap; gap: 4px; }
  .tracks span { padding: 1px 6px; border-radius: var(--r-sm); background: var(--raised); font-size: 12px; }
  .block h3 { font-size: 12px; font-weight: 500; color: var(--text-2); margin-bottom: 8px; }
  .tags { display: flex; flex-wrap: wrap; gap: 6px; }
  .tag { display: inline-flex; align-items: center; gap: 4px; height: 24px; padding: 0 4px 0 8px; border-radius: var(--r-sm); background: var(--raised); border: 1px solid var(--line); font-size: 12px; }
  .tag button { color: var(--text-3); display: grid; place-items: center; width: 16px; height: 16px; border-radius: 3px; }
  .tag button:hover { color: var(--text); background: var(--hover); }
  .tag-add { display: inline-flex; align-items: center; gap: 4px; height: 24px; padding: 0 8px; border-radius: var(--r-sm); border: 1px dashed var(--line-strong); color: var(--text-3); }
  .tag-add input { width: 70px; background: none; border: 0; outline: none; font-size: 12px; color: var(--text); }
  textarea { width: 100%; resize: vertical; min-height: 64px; padding: 8px 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; line-height: 1.5; }
  textarea:focus { border-color: var(--line-strong); }
  .path { font-size: 12px; color: var(--text-2); word-break: break-all; line-height: 1.5; user-select: text; }
  .file-actions { display: flex; flex-direction: column; align-items: flex-start; margin-top: 8px; margin-left: -10px; }
  .file-actions :global(.danger-text) { color: var(--rec); }
  .rename { display: flex; gap: 6px; }
  .rename input { flex: 1; min-width: 0; height: 28px; padding: 0 8px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line-strong); outline: none; }
</style>
