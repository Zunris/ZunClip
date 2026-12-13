<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import type { Media, Usage } from '../lib/types';
  import { bytes, plural } from '../lib/format';
  import ClipCard from '../components/ClipCard.svelte';
  import Viewer from '../components/Viewer.svelte';
  import ImportDialog from '../components/ImportDialog.svelte';
  import Button from '../components/ui/Button.svelte';
  import Pick from '../components/ui/Pick.svelte';
  import Kbd from '../components/ui/Kbd.svelte';
  import ContextMenu, { type MenuItem } from '../components/ui/ContextMenu.svelte';
  import FilterPanel, { type Filters } from '../components/FilterPanel.svelte';
  import { Search, FolderInput, Trash2, Copy, Upload, X, RotateCcw, FolderOpen, Star, Scissors, Play, LayoutGrid, List, Clapperboard, Share2 } from '@lucide/svelte';

  let all = $state<Media[]>([]);
  let tagList = $state<string[]>([]);
  let loading = $state(true);
  let usage = $state<Usage | null>(null);
  let search = $state('');
  let filters = $state<Filters>({ tags: [], games: [], kinds: [], favorites: false, trash: false });
  let sort = $state('date');
  let view = $state<'grid' | 'list'>((localStorage.getItem('vue-biblio') as any) ?? 'grid');
  let selected = $state<Set<number>>(new Set());
  let viewing = $state<Media | null>(null);
  let importing = $state(false);
  let menu = $state<{ x: number; y: number; items: MenuItem[] } | null>(null);
  let lastClicked = -1;
  $effect(() => localStorage.setItem('vue-biblio', view));

  const trash = $derived(filters.trash);
  // Filtrage multiple côté interface : jeux, types, étiquettes (au moins une), favoris.
  const items = $derived(all.filter((m) =>
    (!filters.games.length || filters.games.includes(m.game)) &&
    (!filters.kinds.length || filters.kinds.includes(m.kind)) &&
    (!filters.tags.length || m.tags.some((t) => filters.tags.includes(t))) &&
    (!filters.favorites || m.favorite)));
  async function load() {
    const q = {
      search: search.trim() || null, trash, sort, descending: sort !== 'jeu' && sort !== 'nom',
    };
    const [list, u, tg] = await Promise.all([call<Media[]>('biblio.liste', { requete: q }), call<Usage>('biblio.usage'), call<string[]>('biblio.tags')]);
    all = list; usage = u; tagList = tg ?? []; loading = false;
    if (viewing) viewing = list.find((m) => m.id === viewing!.id) ?? viewing;
  }
  let t = 0;
  $effect(() => { void [search, filters.trash, sort, app.libraryVersion]; clearTimeout(t); t = window.setTimeout(load, search ? 160 : 40); });

  // Regroupement par jour : « jeu. 10 déc. », avec les jeux du jour
  const dayFmt = new Intl.DateTimeFormat('fr-FR', { weekday: 'short', day: 'numeric', month: 'short' });
  const groups = $derived.by(() => {
    const out: { label: string; games: string[]; items: Media[] }[] = [];
    for (const m of items) {
      const k = sort === 'date' ? dayFmt.format(new Date(m.created)) : sort === 'jeu' ? m.game : '';
      const last = out[out.length - 1];
      if (last && last.label === k) { last.items.push(m); if (!last.games.includes(m.game)) last.games.push(m.game); }
      else out.push({ label: k, games: [m.game], items: [m] });
    }
    return out;
  });

  function select(m: Media, e: MouseEvent) {
    const idx = items.indexOf(m);
    const s = new Set(selected);
    if (e.shiftKey && lastClicked >= 0) { const [a, b] = [Math.min(lastClicked, idx), Math.max(lastClicked, idx)]; for (let i = a; i <= b; i++) s.add(items[i].id); }
    else if (s.has(m.id)) s.delete(m.id); else s.add(m.id);
    lastClicked = idx;
    selected = s;
  }
  const ids = $derived([...selected]);

  async function trashIds(list: number[]) {
    await app.run('biblio.corbeille', { ids: list });
    selected = new Set();
    app.toast('success', `${plural(list.length, 'élément mis', 'éléments mis')} à la corbeille`, { label: 'Annuler', run: () => call('biblio.restaurer', { ids: list }).then(load) });
    load();
  }
  async function favorite(m: Media) { await call('biblio.favori', { id: m.id, valeur: !m.favorite }); load(); }
  function share(list: number[]) { app.run('biblio.copier', { ids: list }, list.length > 1 ? 'Fichiers copiés : colle-les dans Discord ou un dossier' : 'Clip copié : colle-le dans Discord (Ctrl+V)'); }

  function menuFor(m: Media, e: MouseEvent) {
    if (!selected.has(m.id)) selected = new Set([m.id]);
    const sel = [...selected], many = sel.length > 1;
    const list: MenuItem[] = trash ? [
      { label: many ? `Restaurer ${sel.length} éléments` : 'Restaurer', icon: RotateCcw, run: async () => { await app.run('biblio.restaurer', { ids: sel }); selected = new Set(); load(); } },
      { separator: true },
      { label: 'Supprimer définitivement', icon: Trash2, danger: true, run: async () => { await app.run('biblio.supprimer', { ids: sel }, 'Supprimé définitivement'); selected = new Set(); load(); } },
    ] : [
      { label: 'Ouvrir', icon: Play, disabled: many, run: () => (viewing = m) },
      ...(m.kind !== 'capture' ? [{ label: "Monter dans l'éditeur", icon: Scissors, disabled: many, run: () => app.openEditor(m) }] : []),
      { label: 'Partager…', icon: Share2, disabled: many || m.kind === 'capture', run: () => (app.shareFor = { media: m }) },
      { label: 'Exporter / compresser…', icon: Upload, disabled: many, run: () => (app.exportFor = { media: m }) },
      { separator: true },
      { label: m.favorite ? 'Retirer des favoris' : 'Ajouter aux favoris', icon: Star, run: async () => { for (const id of sel) await call('biblio.favori', { id, valeur: !m.favorite }); load(); } },
      { label: many ? `Copier ${sel.length} fichiers` : 'Copier le fichier', icon: Copy, run: () => share(sel) },
      { label: "Afficher dans l'Explorateur", icon: FolderOpen, disabled: many, run: () => call('biblio.explorer', { id: m.id }) },
      { separator: true },
      { label: many ? `Mettre ${sel.length} éléments à la corbeille` : 'Mettre à la corbeille', icon: Trash2, danger: true, run: () => trashIds(sel) },
    ];
    menu = { x: e.clientX, y: e.clientY, items: list };
  }

  function createEdit() {
    const m = items.find((x) => selected.has(x.id) && x.kind !== 'capture') ?? items.find((x) => x.kind !== 'capture');
    if (m) app.openEditor(m); else app.toast('info', 'Aucun clip à monter pour le moment.');
  }

  function keys(e: KeyboardEvent) {
    if (viewing || importing || app.exportFor || app.shareFor || menu) return;
    if ((e.target as HTMLElement).closest('input, textarea, select')) return;
    if (e.key === 'Delete' && ids.length && !trash) trashIds(ids);
    if (e.key === 'Escape') selected = new Set();
    if (e.key === 'a' && e.ctrlKey) { e.preventDefault(); selected = new Set(items.map((m) => m.id)); }
    if (e.key === 'f' && e.ctrlKey) { e.preventDefault(); document.getElementById('lib-search')?.focus(); }
  }

  const gameIcons = $derived(Object.fromEntries((usage?.games ?? []).map((g) => [g.game, g.icon])) as Record<string, string | null>);
  const filtered = $derived(filters.games.length + filters.kinds.length + filters.tags.length > 0 || filters.favorites);
  const heading = $derived(trash ? 'Corbeille' : filters.games.length === 1 && !filters.kinds.length ? filters.games[0] : filters.favorites && !filters.games.length ? 'Favoris' : filtered ? 'Clips filtrés' : 'Tous les clips');
  const clipKey = $derived(app.config.hotkeys.find((h) => h.action === 'saveClip' && h.enabled)?.keys ?? 'Alt+F10');
</script>

<svelte:window onkeydown={keys} />

<div class="lib">
  <header class="bar">
    {#if ids.length}
      <Button variant="ghost" icon={X} title="Tout désélectionner" onclick={() => (selected = new Set())} />
      <span class="h">{plural(ids.length, 'sélectionné', 'sélectionnés')}</span>
      <div class="spacer"></div>
      {#if trash}
        <Button icon={RotateCcw} onclick={async () => { await app.run('biblio.restaurer', { ids }); selected = new Set(); load(); }}>Restaurer</Button>
        <Button variant="danger" icon={Trash2} onclick={async () => { await app.run('biblio.supprimer', { ids }, 'Supprimé définitivement'); selected = new Set(); load(); }}>Supprimer définitivement</Button>
      {:else}
        <Button icon={Copy} onclick={() => share(ids)}>Copier</Button>
        {#if ids.length === 1}<Button icon={Upload} onclick={() => { const m = items.find((x) => x.id === ids[0]); if (m) app.exportFor = { media: m }; }}>Exporter</Button>{/if}
        <Button variant="danger" icon={Trash2} onclick={() => trashIds(ids)}>Corbeille</Button>
      {/if}
    {:else}
      <button class="import" onclick={() => (importing = true)} title="Importer des clips (Medal, ShadowPlay, OBS…)"><FolderInput size={17} strokeWidth={1.8} /> Importer</button>
      <span class="vsep"></span>
      <FilterPanel bind:value={filters} games={usage?.games ?? []} tags={tagList} trashCount={usage?.trashCount ?? 0} />
      <span class="h">{heading} <span class="num faint">{items.length}</span></span>
      {#if trash && items.length}<Button variant="danger" size="sm" icon={Trash2} onclick={async () => { await app.run('biblio.vider', {}, 'Corbeille vidée'); load(); }}>Vider la corbeille</Button>{/if}
      <div class="spacer"></div>
      {#if !trash}<Button variant="secondary" size="sm" icon={Clapperboard} onclick={createEdit}>Créer un montage</Button>{/if}
      <div class="ctl"><Pick value={sort} onchange={(v) => (sort = v)} label="Trier" options={[
        { value: 'date', label: 'Plus récents' }, { value: 'duree', label: 'Plus longs' }, { value: 'taille', label: 'Plus lourds' }, { value: 'jeu', label: 'Par jeu' }, { value: 'nom', label: 'Par nom' }]} /></div>
      <div class="views" role="radiogroup" aria-label="Affichage">
        <button role="radio" aria-checked={view === 'grid'} class:on={view === 'grid'} onclick={() => (view = 'grid')} title="Grandes vignettes"><LayoutGrid size={16} /></button>
        <button role="radio" aria-checked={view === 'list'} class:on={view === 'list'} onclick={() => (view = 'list')} title="Liste"><List size={16} /></button>
      </div>
      <label class="search">
        <Search size={15} strokeWidth={1.75} />
        <input id="lib-search" bind:value={search} placeholder="Rechercher" spellcheck="false" />
        {#if search}<button class="clear" onclick={() => (search = '')} aria-label="Effacer"><X size={13} /></button>{/if}
      </label>
    {/if}
  </header>

  <div class="scroll">
    {#if app.welcome && !trash}
      {@const conflict = (app.state?.conflicts ?? []).find((c) => c.includes(clipKey))}
      <div class="welcome">
        <img src="./logo.png" alt="" width="40" height="40" />
        <div class="wtext">
          <strong>ZunClip est prêt.</strong>
          <span class="muted">Il garde en permanence les dernières minutes. En jeu, appuie sur <Kbd keys={clipKey} /> pour sauvegarder un clip.</span>
          {#if conflict}<span class="wwarn">{clipKey} est déjà utilisé par un autre logiciel : choisis un autre raccourci.</span>{/if}
        </div>
        <Button size="sm" variant={conflict ? 'primary' : 'secondary'} onclick={() => app.openSettings('raccourcis')}>Changer le raccourci</Button>
        <button class="wclose" aria-label="Fermer" onclick={() => (app.welcome = false)}><X size={14} /></button>
      </div>
    {/if}

    {#if loading}
      <div class="grid">{#each Array(6) as _}<div class="skel"><div class="skeleton" style="aspect-ratio:16/9;border-radius:0"></div><div style="padding:14px 16px"><div class="skeleton" style="height:10px;width:30%"></div><div class="skeleton" style="height:14px;width:70%;margin-top:8px"></div></div></div>{/each}</div>
    {:else if items.length === 0}
      <div class="empty">
        {#if trash}
          <h2>La corbeille est vide</h2>
          <p class="muted">Les clips supprimés restent ici 14 jours avant d'être effacés.</p>
        {:else if search || filtered}
          <h2>Aucun résultat</h2>
          <p class="muted">{search ? `Rien ne correspond à « ${search} ».` : 'Aucun élément pour ce filtre.'}</p>
          <Button onclick={() => { search = ''; filters = { tags: [], games: [], kinds: [], favorites: false, trash: false }; }}>Afficher tout</Button>
        {:else}
          <img src="./logo.png" alt="" width="72" height="72" />
          <h2>Aucun clip pour l'instant</h2>
          <p class="muted">En jeu, appuie sur <Kbd keys={clipKey} /> : les dernières secondes de jeu sont sauvegardées ici.</p>
          <Button icon={FolderInput} onclick={() => (importing = true)}>Importer des clips existants</Button>
        {/if}
      </div>
    {:else}
      {#each groups as grp (grp.label)}
        {#if grp.label}<h3 class="day"><span>{grp.label}</span>{#if sort === 'date'}<span class="games">{grp.games.slice(0, 3).join(' & ')}{grp.games.length > 3 ? ` et ${grp.games.length - 3} autres` : ''}</span>{/if}</h3>{/if}
        <div class={view === 'grid' ? 'grid' : 'rows'}>
          {#each grp.items as m (m.id)}
            <ClipCard {m} icon={gameIcons[m.game] ?? null} onexport={() => (app.exportFor = { media: m })} list={view === 'list'} selected={selected.has(m.id)} onopen={() => (viewing = m)} onselect={(e) => select(m, e)}
              onedit={() => app.openEditor(m)} onmenu={(e) => menuFor(m, e)} onshare={() => share([m.id])} onfavorite={() => favorite(m)} />
          {/each}
        </div>
      {/each}
      {#if usage}<p class="usage num faint">{bytes(usage.total)} de clips, {bytes(usage.free)} libres sur le disque</p>{/if}
    {/if}
  </div>
</div>

{#if viewing}<Viewer media={viewing} list={items} onclose={() => (viewing = null)} onchange={load} onnavigate={(m) => (viewing = m)} />{/if}
{#if menu}<ContextMenu x={menu.x} y={menu.y} items={menu.items} onclose={() => (menu = null)} />{/if}
{#if importing}<ImportDialog onclose={() => { importing = false; load(); }} />{/if}

<style>
  .lib { display: flex; flex-direction: column; height: 100%; min-height: 0; }
  .bar { display: flex; align-items: center; gap: 8px; height: 60px; padding: 0 16px; flex: none; min-width: 0; border-bottom: 1px solid var(--line); }
  .import { display: flex; align-items: center; gap: 8px; height: 34px; padding: 0 10px; border-radius: var(--r); font-weight: 600; }
  .import:hover { background: var(--raised); }
  .vsep { width: 1px; height: 22px; background: var(--line-strong); margin: 0 4px; }
  .h { font-size: 13px; font-weight: 600; color: var(--text-2); white-space: nowrap; margin-left: 6px; }
  .h .num { font-weight: 500; }
  .spacer { flex: 1; }
  .search { display: flex; align-items: center; gap: 8px; height: 34px; padding: 0 10px; flex: 0 1 240px; min-width: 100px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); color: var(--text-3); }
  .search:focus-within { border-color: var(--line-strong); color: var(--text-2); }
  .search input { flex: 1; min-width: 0; background: none; border: 0; outline: none; color: var(--text); }
  .search input::placeholder { color: var(--text-3); }
  .clear { color: var(--text-3); display: grid; place-items: center; }
  .ctl { height: 34px; display: flex; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); }
  .views { display: flex; height: 34px; padding: 2px; gap: 2px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); }
  .views button { width: 30px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .views button:hover { color: var(--text); }
  .views button.on { background: var(--raised); color: var(--text); }
  .scroll { flex: 1; overflow: auto; padding: 4px 20px 24px; }
  .day { display: flex; align-items: baseline; gap: 10px; margin: 18px 0 10px; font-size: 12px; font-weight: 700; letter-spacing: 0.04em; text-transform: uppercase; }
  .games { font-weight: 500; letter-spacing: 0; text-transform: none; color: var(--text-3); }
  .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(290px, 1fr)); gap: 18px; }
  .rows { display: flex; flex-direction: column; gap: 8px; }
  .skel { border-radius: var(--r-lg); background: var(--raised); overflow: hidden; }
  .empty { max-width: 440px; margin: 14vh auto 0; display: flex; flex-direction: column; align-items: center; gap: 12px; text-align: center; }
  .empty p { line-height: 1.7; }
  .usage { text-align: center; font-size: 12px; margin-top: 28px; }
  .welcome { display: flex; align-items: center; gap: 14px; margin: 4px 0 8px; padding: 14px 16px; border-radius: var(--r-lg); background: var(--raised); border: 1px solid var(--line); }
  .wtext { flex: 1; display: flex; flex-direction: column; gap: 2px; line-height: 1.6; }
  .wwarn { color: var(--warn); font-size: 12px; }
  .wclose { width: 24px; height: 24px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .wclose:hover { color: var(--text); background: var(--hover); }
</style>
