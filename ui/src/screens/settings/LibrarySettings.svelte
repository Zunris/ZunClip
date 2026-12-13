<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import Row from '../../components/ui/Row.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Select from '../../components/ui/Select.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Button from '../../components/ui/Button.svelte';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  async function pick() {
    const d = await call<string | null>('dialogue.dossier', { titre: 'Dossier des clips' });
    if (d) { c.library.rootFolder = d; save(); app.libraryVersion++; }
  }
  const example = $derived(c.library.namingPattern.replace('{jeu}', 'Valorant').replace('{date}', '2026-12-12').replace('{heure}', '21-04-37').replace('{duree}', '30s').replace('{type}', 'clip'));
  const tokens = ['{jeu}', '{date}', '{heure}', '{duree}', '{type}'];
</script>

<Row label="Dossier des clips" hint={c.library.rootFolder}>
  <Button size="sm" onclick={() => call('biblio.dossier')}>Ouvrir</Button>
  <Button size="sm" onclick={pick}>Changer</Button>
</Row>
<Row label="Un sous-dossier par jeu" hint="Valorant\…, Apex Legends\…">
  <Toggle bind:checked={c.library.folderPerGame} onchange={save} label="Un sous-dossier par jeu" />
</Row>
<Row label="Nom des fichiers" hint="Exemple : {example}.mp4" vertical>
  <div class="pattern">
    <input class="num" bind:value={c.library.namingPattern} onchange={save} spellcheck="false" aria-label="Modèle de nom" />
    <div class="tokens">{#each tokens as t}<button class="tok num" onclick={() => { c.library.namingPattern += (c.library.namingPattern ? '_' : '') + t; save(); }}>{t}</button>{/each}</div>
  </div>
</Row>
<Row label="Format des captures d'écran">
  <Segmented bind:value={c.library.screenshotFormat} onchange={save} label="Format" options={[{ value: 'png', label: 'PNG' }, { value: 'jpg', label: 'JPG' }]} />
</Row>

<h3 class="sub">Nettoyage automatique</h3>
<p class="muted small">Les favoris ne sont jamais supprimés. Les éléments supprimés passent par la corbeille.</p>
<Row label="Supprimer les clips plus anciens que">
  <Select bind:value={c.library.autoDeleteDays} onchange={save} width="160px" label="Âge maximal" options={[
    { value: 0, label: 'Jamais' }, { value: 7, label: '7 jours' }, { value: 14, label: '14 jours' }, { value: 30, label: '30 jours' }, { value: 90, label: '3 mois' }, { value: 365, label: '1 an' }]} />
</Row>
<Row label="Taille maximale du dossier" hint="Au-delà, les plus anciens clips non favoris sont supprimés définitivement.">
  <Select bind:value={c.library.maxSizeGb} onchange={save} width="160px" label="Taille maximale" options={[
    { value: 0, label: 'Illimitée' }, { value: 25, label: '25 Go' }, { value: 50, label: '50 Go' }, { value: 100, label: '100 Go' }, { value: 250, label: '250 Go' }, { value: 500, label: '500 Go' }]} />
</Row>
<Row label="Alerte d'espace disque" hint="Prévient et arrête proprement l'enregistrement avant que le disque soit plein.">
  <Select bind:value={c.library.lowDiskWarningGb} onchange={save} width="160px" label="Seuil" options={[2, 5, 10, 20, 50].map((v) => ({ value: v, label: `Sous ${v} Go libres` }))} />
</Row>
<Row label="Nettoyer maintenant">
  <Button size="sm" onclick={async () => { const n = await app.run<number>('biblio.nettoyer'); if (n != null) app.toast('success', n ? `${n} élément${n > 1 ? 's' : ''} nettoyé${n > 1 ? 's' : ''}` : 'Rien à nettoyer'); }}>Lancer le nettoyage</Button>
</Row>

<style>
  .pattern { display: flex; flex-direction: column; gap: 8px; }
  .pattern input { height: 34px; padding: 0 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; }
  .pattern input:focus { border-color: var(--line-strong); }
  .tokens { display: flex; gap: 6px; }
  .tok { font-size: 12px; height: 24px; padding: 0 8px; border-radius: var(--r-sm); background: var(--raised); border: 1px solid var(--line); color: var(--text-2); }
  .tok:hover { color: var(--text); border-color: var(--line-strong); }
  .sub { margin: 32px 0 4px; font-size: 13px; }
  .small { font-size: 12px; }
</style>
