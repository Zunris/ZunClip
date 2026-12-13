<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import type { GameProfile } from '../../lib/types';
  import Row from '../../components/ui/Row.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Select from '../../components/ui/Select.svelte';
  import Button from '../../components/ui/Button.svelte';
  import { X, Trash2, ChevronDown, RefreshCw } from '@lucide/svelte';
  import { slide } from 'svelte/transition';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  let apps = $state<{ exe: string; name: string }[]>([]);
  let current = $state<{ name: string; exe: string; isKnownGame: boolean } | null>(null);
  let open = $state<string | null>(null);
  call('applications').then((a) => (apps = a));
  call('jeux.actuel').then((g) => (current = g));

  type Sources = {
    launchers: { launcher: string; count: number }[]; installes: { name: string; launcher: string }[]; dernierScan: string;
    discord: { count: number; updated: string | null; error: string | null }; connus: number;
  };
  let sources = $state<Sources | null>(null);
  let busy = $state<'scan' | 'discord' | null>(null);
  let showInstalled = $state(false);
  const loadSources = () => call<Sources>('jeux.sources').then((s) => (sources = s)).catch(() => {});
  loadSources();
  async function rescan() { busy = 'scan'; const s = await app.run<Sources>('jeux.rescanner'); if (s) sources = s; busy = null; }
  async function updateDiscord() { busy = 'discord'; const s = await app.run<Sources>('jeux.discord', {}, 'Base de jeux Discord à jour'); if (s) sources = s; busy = null; }
  const day = (d: string | null) => (d ? new Date(d).toLocaleDateString('fr-FR', { day: 'numeric', month: 'long' }) : '');
  const nf = new Intl.NumberFormat('fr-FR');
  const installedCount = $derived(sources ? sources.launchers.filter((l) => l.launcher !== 'Windows').reduce((a, l) => a + l.count, 0) : 0);

  function addGame(exe: string) {
    const a = apps.find((x) => x.exe === exe);
    if (!a || c.games.customGames.some((g) => g.exe === exe)) return;
    c.games.customGames = [...c.games.customGames, { exe, name: a.name }];
    c.games.excluded = c.games.excluded.filter((x) => x !== exe);
    save();
  }
  function exclude(exe: string) {
    if (!exe || c.games.excluded.includes(exe)) return;
    c.games.excluded = [...c.games.excluded, exe];
    c.games.customGames = c.games.customGames.filter((g) => g.exe !== exe);
    save();
  }
  function addProfile(exe: string) {
    if (!exe || c.games.profiles.some((p) => p.exe === exe)) return;
    const name = apps.find((a) => a.exe === exe)?.name ?? c.games.customGames.find((g) => g.exe === exe)?.name ?? exe;
    const p: GameProfile = { exe, name, enabled: true, fps: null, resolution: null, bitrateKbps: null, codec: null, preset: null, bufferSeconds: null, captureMode: null, disabledAudioSources: [] };
    c.games.profiles = [...c.games.profiles, p];
    open = exe;
    save();
  }
  const opt = (v: any) => (v === '' ? null : v);
</script>

{#if current}
  <div class="now"><span class="dot"></span>Au premier plan : <strong>{current.name}</strong> <span class="faint">({current.exe}{current.isKnownGame ? ', jeu reconnu' : ''})</span></div>
{/if}

<Row label="Détecter les jeux automatiquement" hint="Jeux de vos launchers, moteurs de jeu (Unity, Unreal, Godot…), plein écran et charge du GPU. Sert à nommer et ranger les clips par jeu. Aucune injection dans les jeux.">
  <Toggle bind:checked={c.games.autoDetect} onchange={save} label="Détecter les jeux" />
</Row>
<Row label="Base de jeux de Discord" hint={sources?.discord.count
    ? `${nf.format(sources.discord.count)} jeux reconnus${sources.discord.updated ? `, mise à jour le ${day(sources.discord.updated)}` : ''}${sources.discord.error ? `. Dernier essai : ${sources.discord.error}` : ''}. Téléchargée chaque semaine depuis discord.com, sans rien envoyer sur vous.`
    : 'Des dizaines de milliers de jeux, téléchargés chaque semaine depuis discord.com (aucune donnée envoyée sur vous). Pas encore téléchargée.'}>
  {#if c.games.useDiscordList}<Button size="sm" variant="ghost" icon={RefreshCw} busy={busy === 'discord'} onclick={updateDiscord}>Mettre à jour</Button>{/if}
  <Toggle bind:checked={c.games.useDiscordList} onchange={save} label="Base de jeux de Discord" />
</Row>

<h3 class="sub">Jeux installés</h3>
<p class="muted small">Trouvés dans vos launchers et dans la liste de jeux de Windows. Tout programme lancé depuis leurs dossiers est reconnu, même les petits jeux indé. Un jeu installé ensuite est pris en compte tout seul.</p>
<div class="sources">
  {#if sources}
    <div class="chips">
      {#each sources.launchers as l}<span class="chip src">{l.launcher === 'Windows' ? 'Windows (Game Bar)' : l.launcher}<span class="num faint">{l.count}</span></span>{/each}
      {#if !sources.launchers.length}<span class="faint small">Aucun launcher trouvé.</span>{/if}
    </div>
    <div class="srcfoot">
      {#if installedCount}<button class="linkish" onclick={() => (showInstalled = !showInstalled)}>{showInstalled ? 'Masquer' : 'Voir'} les {installedCount} jeux</button>{/if}
      <span class="sp"></span>
      <Button size="sm" variant="ghost" icon={RefreshCw} busy={busy === 'scan'} onclick={rescan}>Rechercher à nouveau</Button>
    </div>
    {#if showInstalled}
      <ul class="installed" transition:slide={{ duration: 160 }}>
        {#each sources.installes as g}<li><span>{g.name}</span><span class="faint">{g.launcher}</span></li>{/each}
      </ul>
    {/if}
  {:else}<span class="faint small">Recherche des jeux installés…</span>{/if}
</div>
<Row label="Démarrer le buffer quand un jeu se lance" hint="Le buffer peut rester coupé hors jeu pour économiser la mémoire.">
  <Toggle bind:checked={c.games.autoStartBufferOnGame} onchange={save} label="Démarrer au lancement d'un jeu" />
</Row>
<Row label="Arrêter le buffer quand le jeu se ferme">
  <Toggle bind:checked={c.games.autoStopBufferOnExit} onchange={save} label="Arrêter à la fermeture du jeu" />
</Row>

<h3 class="sub">Jeux ajoutés et exclus</h3>
<p class="muted small">Ajoutez un jeu qui n'est pas reconnu, ou excluez une application détectée à tort. Aussi depuis l'icône de ZunClip près de l'horloge : « Ajouter ce jeu » ou « Ignorer ce jeu » pour le programme que vous venez d'utiliser.</p>
<div class="lists">
  <div>
    <span class="lt">Toujours des jeux</span>
    <div class="chips">
      {#each c.games.customGames as g}<span class="chip">{g.name}<button aria-label="Retirer" onclick={() => { c.games.customGames = c.games.customGames.filter((x) => x.exe !== g.exe); save(); }}><X size={12} /></button></span>{/each}
      <Select value="" width="230px" label="Ajouter un jeu" onchange={(v) => v && addGame(v)} options={[{ value: '', label: 'Ajouter un jeu ouvert' }, ...apps.map((a) => ({ value: a.exe, label: a.name }))]} />
    </div>
  </div>
  <div>
    <span class="lt">Jamais des jeux</span>
    <div class="chips">
      {#each c.games.excluded as e}<span class="chip ex">{e}<button aria-label="Retirer" onclick={() => { c.games.excluded = c.games.excluded.filter((x) => x !== e); save(); }}><X size={12} /></button></span>{/each}
      <Select value="" width="230px" label="Exclure" onchange={(v) => v && exclude(v)} options={[{ value: '', label: 'Exclure une application' }, ...apps.map((a) => ({ value: a.exe, label: a.name }))]} />
    </div>
  </div>
</div>

<h3 class="sub">Profils par jeu</h3>
<p class="muted small">Réglages qui remplacent les réglages généraux pendant que ce jeu tourne. Un champ laissé sur « Général » reprend le réglage habituel.</p>
<div class="profiles">
  {#each c.games.profiles as p (p.exe)}
    <div class="prof">
      <button class="head" onclick={() => (open = open === p.exe ? null : p.exe)} aria-expanded={open === p.exe}>
        <span class="pn">{p.name}</span><span class="faint">{p.exe}</span>
        <span class="spacer"></span>
        <ChevronDown size={16} class={open === p.exe ? 'rot' : ''} />
      </button>
      {#if open === p.exe}
        <div class="body" transition:slide={{ duration: 180 }}>
          <div class="fields">
            <label><span>Images par seconde</span><Select value={p.fps ?? ''} onchange={(v) => { p.fps = opt(v) && Number(v); save(); }} width="100%" label="FPS"
              options={[{ value: '', label: 'Général' }, ...[30, 60, 120, 144, 240].map((v) => ({ value: v, label: String(v) }))]} /></label>
            <label><span>Résolution</span><Select value={p.resolution ?? ''} onchange={(v) => { p.resolution = opt(v); save(); }} width="100%" label="Résolution"
              options={[{ value: '', label: 'Générale' }, { value: 'native', label: 'Native' }, { value: '1440', label: '1440p' }, { value: '1080', label: '1080p' }, { value: '720', label: '720p' }]} /></label>
            <label><span>Codec</span><Select value={p.codec ?? ''} onchange={(v) => { p.codec = opt(v); save(); }} width="100%" label="Codec"
              options={[{ value: '', label: 'Général' }, { value: 'h264', label: 'H.264' }, { value: 'hevc', label: 'HEVC' }, { value: 'av1', label: 'AV1' }]} /></label>
            <label><span>Qualité</span><Select value={p.preset ?? ''} onchange={(v) => { p.preset = opt(v); save(); }} width="100%" label="Qualité"
              options={[{ value: '', label: 'Générale' }, { value: 'light', label: 'Léger' }, { value: 'balanced', label: 'Équilibré' }, { value: 'max', label: 'Qualité maximale' }]} /></label>
            <label><span>Durée du buffer</span><Select value={p.bufferSeconds ?? ''} onchange={(v) => { p.bufferSeconds = opt(v) && Number(v); save(); }} width="100%" label="Buffer"
              options={[{ value: '', label: 'Générale' }, ...[30, 60, 120, 300, 600].map((v) => ({ value: v, label: v < 60 ? `${v} s` : `${v / 60} min` }))]} /></label>
            <label><span>Capture</span><Select value={p.captureMode ?? ''} onchange={(v) => { p.captureMode = opt(v); save(); }} width="100%" label="Capture"
              options={[{ value: '', label: 'Générale' }, { value: 'activeGame', label: 'Fenêtre du jeu' }, { value: 'monitor', label: 'Écran' }]} /></label>
          </div>
          <div class="audio">
            <span class="faint small">Sources audio enregistrées pour ce jeu</span>
            <div class="chips">
              {#each c.audio.sources.filter((s) => s.enabled) as s}
                <label class="ck"><input type="checkbox" checked={!p.disabledAudioSources.includes(s.id)}
                  onchange={(e) => { p.disabledAudioSources = (e.target as HTMLInputElement).checked ? p.disabledAudioSources.filter((x) => x !== s.id) : [...p.disabledAudioSources, s.id]; save(); }} /> {s.name}</label>
              {/each}
            </div>
          </div>
          <div class="foot">
            <label class="ck"><input type="checkbox" bind:checked={p.enabled} onchange={save} /> Profil actif</label>
            <Button size="sm" variant="ghost" icon={Trash2} onclick={() => { c.games.profiles = c.games.profiles.filter((x) => x.exe !== p.exe); save(); }}>Supprimer le profil</Button>
          </div>
        </div>
      {/if}
    </div>
  {:else}
    <p class="faint small empty">Aucun profil. Tous les jeux utilisent les réglages généraux.</p>
  {/each}
</div>
<div class="addp">
  <Select value="" width="280px" label="Créer un profil" onchange={(v) => v && addProfile(v)}
    options={[{ value: '', label: 'Créer un profil pour…' }, ...c.games.customGames.map((g) => ({ value: g.exe, label: g.name })), ...apps.filter((a) => !c.games.customGames.some((g) => g.exe === a.exe)).map((a) => ({ value: a.exe, label: a.name }))]} />
</div>

<style>
  .now { display: flex; align-items: center; gap: 8px; padding: 10px 14px; border-radius: var(--r-lg); background: var(--surface); border: 1px solid var(--line); margin-bottom: 8px; }
  .dot { width: 6px; height: 6px; border-radius: 50%; background: var(--accent); }
  .sub { margin: 32px 0 4px; font-size: 13px; }
  .small { font-size: 12px; line-height: 1.6; }
  .sources { margin-top: 12px; padding: 12px 14px; border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); display: flex; flex-direction: column; gap: 10px; }
  .chip.src { gap: 8px; padding-right: 10px; }
  .srcfoot { display: flex; align-items: center; gap: 8px; }
  .sp { flex: 1; }
  .linkish { color: var(--accent); font-size: 12px; font-weight: 500; }
  .installed { list-style: none; margin: 0; padding: 0; max-height: 260px; overflow: auto; border-top: 1px solid var(--line); }
  .installed li { display: flex; justify-content: space-between; gap: 12px; padding: 6px 2px; border-bottom: 1px solid var(--line); font-size: 12.5px; }
  .lt { display: block; font-size: 12px; color: var(--text-2); margin-bottom: 6px; }
  .lists { display: flex; flex-direction: column; gap: 10px; margin-top: 12px; }
  .chips { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
  .chip { display: inline-flex; align-items: center; gap: 6px; height: 28px; padding: 0 4px 0 10px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); }
  .chip.ex { text-decoration: line-through; text-decoration-color: var(--text-3); }
  .chip button { width: 20px; height: 20px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .chip button:hover { color: var(--text); background: var(--hover); }
  .profiles { margin-top: 12px; border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); }
  .prof { border-top: 1px solid var(--line); }
  .prof:first-child { border-top: 0; }
  .head { width: 100%; display: flex; align-items: center; gap: 10px; padding: 12px 14px; text-align: left; color: var(--text-2); }
  .head :global(.rot) { transform: rotate(180deg); }
  .pn { font-weight: 500; color: var(--text); }
  .spacer { flex: 1; }
  .body { padding: 0 14px 14px; display: flex; flex-direction: column; gap: 14px; }
  .fields { display: grid; grid-template-columns: repeat(3, 1fr); gap: 12px; }
  .fields label { display: flex; flex-direction: column; gap: 6px; font-size: 12px; color: var(--text-2); }
  .audio { display: flex; flex-direction: column; gap: 8px; }
  .ck { display: inline-flex; align-items: center; gap: 6px; }
  .ck input { accent-color: var(--accent); }
  .foot { display: flex; justify-content: space-between; align-items: center; }
  .empty { padding: 14px; }
  .addp { margin-top: 12px; }
</style>
