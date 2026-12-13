<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import Row from '../../components/ui/Row.svelte';
  import Select from '../../components/ui/Select.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Button from '../../components/ui/Button.svelte';
  import { X, Plus } from '@lucide/svelte';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  const displays = $derived(app.state!.displays);
  let windows = $state<{ exe: string; title: string }[]>([]);
  let apps = $state<{ exe: string; name: string }[]>([]);
  call('fenetres').then((w) => (windows = w));
  call('applications').then((a) => (apps = a));
  let newHidden = $state('');

  const hdrScreen = $derived(displays.some((d) => d.hdr));
  function addHidden(v: string) {
    v = v.trim();
    if (!v || c.privacy.hiddenWindows.includes(v)) return;
    c.privacy.hiddenWindows = [...c.privacy.hiddenWindows, v];
    newHidden = '';
    save();
  }
</script>

<Row label="Que capturer" hint={c.capture.mode === 'activeGame' ? "Uniquement la fenêtre du jeu : le bureau, Discord, le navigateur et les notifications ne sont jamais filmés, même après un Alt+Tab. Sans jeu ouvert, ZunClip attend." : c.capture.mode === 'monitor' ? "Tout l'écran : bureau, fenêtres et notifications compris." : ''}>
  <Segmented bind:value={c.capture.mode} onchange={save} label="Mode de capture" options={[
    { value: 'activeGame', label: 'Jeu uniquement' }, { value: 'monitor', label: 'Bureau (écran)' }, { value: 'window', label: 'Fenêtre' }, { value: 'region', label: 'Zone' }]} />
</Row>

{#if c.capture.mode === 'monitor' || c.capture.mode === 'region'}
  <Row label="Écran">
    <Select bind:value={c.capture.monitorDevice} onchange={save} width="300px" label="Écran"
      options={[{ value: '', label: 'Écran principal' }, ...displays.map((d) => ({ value: d.id, label: `${d.name}, ${d.width}×${d.height} à ${d.hz} Hz${d.hdr ? ', HDR' : ''}` }))]} />
  </Row>
{/if}

{#if c.capture.mode === 'window'}
  <Row label="Fenêtre" hint="La fenêtre est retrouvée par son application, même si son titre change.">
    <Select bind:value={c.capture.windowExe} width="300px" label="Fenêtre" onchange={(v) => { c.capture.windowTitle = ''; save(); }}
      options={[{ value: '', label: 'Choisir une fenêtre' }, ...windows.map((w) => ({ value: w.exe, label: `${w.title} (${w.exe})` }))]} />
  </Row>
{/if}

{#if c.capture.mode === 'region'}
  <Row label="Zone" hint="Position et taille en pixels, depuis le coin haut gauche de l'écran choisi.">
    <div class="xywh">
      {#each [['regionX', 'X'], ['regionY', 'Y'], ['regionWidth', 'Largeur'], ['regionHeight', 'Hauteur']] as [k, l]}
        <label><span class="faint">{l}</span><input class="num" type="number" min="0" bind:value={(c.capture as any)[k]} onchange={save} /></label>
      {/each}
    </div>
  </Row>
{/if}

<Row label="Afficher le curseur">
  <Toggle bind:checked={c.capture.captureCursor} onchange={save} label="Afficher le curseur" />
</Row>

<Row label="HDR" hint={hdrScreen ? 'Un écran HDR est actif. La conversion en SDR donne des clips lisibles partout.' : 'Aucun écran HDR détecté pour le moment.'}>
  <Segmented bind:value={c.capture.hdr} onchange={save} label="HDR" options={[{ value: 'toneMapToSdr', label: 'Convertir en SDR' }, { value: 'keepHdr', label: 'Garder le HDR' }]} />
</Row>
{#if c.capture.hdr === 'keepHdr'}
  <p class="note">La conservation du HDR (10 bits) n'est pas encore disponible : les clips sont convertis en SDR.</p>
{/if}

<Row label="Méthode de capture" hint="Windows Graphics Capture est la plus compatible (fenêtré, sans bordure, plein écran). Les deux sont sans risque pour les anti-triche.">
  <Select bind:value={c.capture.method} onchange={save} width="220px" label="Méthode" options={[
    { value: 'auto', label: 'Automatique' }, { value: 'wgc', label: 'Windows Graphics Capture' }, { value: 'dxgi', label: 'Duplication DXGI' }]} />
</Row>

<Row label="Carte graphique" hint="Utilisée pour capturer et encoder. Sur un portable à deux GPU, choisissez celle qui affiche le jeu.">
  <Select bind:value={c.capture.adapter} onchange={save} width="300px" label="Carte graphique"
    options={[{ value: '', label: 'Automatique (meilleur encodeur)' }, ...app.state!.adapters.map((a) => ({ value: a.name, label: a.name }))]} />
</Row>

<h3 class="sub">Confidentialité</h3>
<Row label="Masquer des fenêtres" hint="Ces applications sont masquées dans les clips quand elles sont visibles à l'écran.">
  <Segmented bind:value={c.privacy.style} onchange={save} size="sm" label="Style du masque" options={[{ value: 'blur', label: 'Flou' }, { value: 'black', label: 'Noir' }]} />
</Row>
<div class="chips">
  {#each c.privacy.hiddenWindows as w}
    <span class="chip">{w.startsWith('titre:') ? `Titre contenant « ${w.slice(6)} »` : w}
      <button aria-label="Retirer {w}" onclick={() => { c.privacy.hiddenWindows = c.privacy.hiddenWindows.filter((x) => x !== w); save(); }}><X size={12} /></button></span>
  {/each}
  <Select value="" width="220px" label="Ajouter une application" onchange={(v) => v && addHidden(v)}
    options={[{ value: '', label: 'Ajouter une application ouverte' }, ...apps.filter((a) => !c.privacy.hiddenWindows.includes(a.exe)).map((a) => ({ value: a.exe, label: a.name }))]} />
  <form class="add" onsubmit={(e) => { e.preventDefault(); addHidden(newHidden.includes('.exe') ? newHidden : 'titre:' + newHidden); }}>
    <input bind:value={newHidden} placeholder="nom.exe ou mot du titre" spellcheck="false" />
    <Button size="sm" icon={Plus} type="submit" disabled={!newHidden.trim()} title="Ajouter" />
  </form>
</div>

<style>
  .xywh { display: flex; gap: 8px; }
  .xywh label { display: flex; flex-direction: column; gap: 2px; font-size: 11px; }
  input { height: 32px; padding: 0 8px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); outline: none; }
  input:focus { border-color: var(--line-strong); }
  .xywh input { width: 84px; }
  .note { font-size: 12px; color: var(--warn); margin: -4px 0 12px; }
  .sub { margin: 32px 0 4px; font-size: 13px; }
  .chips { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; padding-bottom: 8px; }
  .chip { display: inline-flex; align-items: center; gap: 6px; height: 28px; padding: 0 4px 0 10px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); }
  .chip button { width: 20px; height: 20px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .chip button:hover { color: var(--text); background: var(--hover); }
  .add { display: flex; gap: 6px; }
  .add input { width: 180px; height: 28px; }
</style>
