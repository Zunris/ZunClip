<script lang="ts">
  // Barre du haut (façon Medal) : logo, état de la capture, touche + durée du clip, résolution / fps / qualité,
  // bouton Clipper, enregistrement, micro, exports, réglages rapides, puis les boutons de fenêtre.
  // Les zones vides déplacent la fenêtre (double-clic : agrandir).
  import { app } from '../lib/app.svelte';
  import { call, on, inApp } from '../lib/bridge';
  import { duration } from '../lib/format';
  import MenuButton from './ui/MenuButton.svelte';
  import type { MenuItem } from './ui/ContextMenu.svelte';
  import Kbd from './ui/Kbd.svelte';
  import Segmented from './ui/Segmented.svelte';
  import ExportQueue from './ExportQueue.svelte';
  import QuickSettings from './QuickSettings.svelte';
  import { Monitor, Gamepad2, Check, Power, Circle, Square, Download, Mic, MicOff, Keyboard, LoaderCircle, ChevronDown, Settings, RefreshCw } from '@lucide/svelte';
  import { fly } from 'svelte/transition';

  let maximized = $state(false);
  if (inApp) call<boolean>('fenetre.etat').then((v) => (maximized = v));
  on('fenetre', (d) => (maximized = d.maximized));

  const s = $derived(app.stats);
  const c = $derived(app.config);
  const save = () => app.queueSave();
  const running = $derived(s?.state === 'Running');
  const busy = $derived(s?.state === 'Starting' || s?.state === 'Restarting');
  const status = $derived(
    s?.recording ? { text: `Enregistrement ${duration(s.recordingSeconds)}`, cls: 'rec' }
    : running ? { text: s?.game ? `Prêt : ${s.game}` : 'Prêt à capturer', cls: 'ok' }
    : s?.state === 'WaitingForGame' ? { text: "En attente d'un jeu", cls: 'muted' }
    : busy ? { text: 'Démarrage…', cls: 'muted' }
    : s?.state === 'Error' ? { text: 'Capture interrompue', cls: 'warn' }
    : { text: 'Buffer désactivé', cls: 'muted' });

  function statusItems(): MenuItem[] {
    const ck = (on: boolean) => (on ? Check : undefined);
    return [
      { label: 'Jeu uniquement (fenêtre du jeu)', icon: ck(c.capture.mode === 'activeGame') ?? Gamepad2, run: () => { c.capture.mode = 'activeGame'; save(); } },
      { separator: true },
      ...app.state!.displays.map((d) => ({ label: d.primary ? `Bureau : écran principal (${d.name})` : `Bureau : ${d.name}`, icon: ck(c.capture.mode === 'monitor' && (c.capture.monitorDevice === (d.primary ? '' : d.id) || (d.primary && c.capture.monitorDevice === d.id))) ?? Monitor,
        run: () => { c.capture.mode = 'monitor'; c.capture.monitorDevice = d.primary ? '' : d.id; save(); } })),
      { separator: true },
      { label: c.buffer.enabled ? 'Désactiver le replay buffer' : 'Activer le replay buffer', icon: Power, run: () => { c.buffer.enabled = !c.buffer.enabled; save(); app.run(c.buffer.enabled ? 'moteur.demarrer' : 'moteur.arreter'); } },
      { label: 'Fenêtre, zone, HDR…', icon: Settings, run: () => app.openSettings('capture') },
    ];
  }

  const clipKey = $derived(c.hotkeys.find((h) => h.action === 'saveClip' && h.enabled && !h.seconds)?.keys ?? '');
  const clipSecs = $derived(c.buffer.defaultClipSeconds || c.buffer.durationSeconds);
  const human = (v: number) => (v < 60 ? `${v}s` : v % 60 ? duration(v) : `${v / 60} min`);
  function clipItems(): MenuItem[] {
    return [
      ...[15, 30, 45, 60, 90, 120, 180, 300, 600].map((v) => ({ label: `Clip ${human(v)}`, icon: clipSecs === v ? Check : undefined,
        run: () => { c.buffer.defaultClipSeconds = v; if (c.buffer.durationSeconds < v) c.buffer.durationSeconds = v; save(); } })),
      { separator: true },
      { label: 'Changer la touche…', icon: Keyboard, run: () => app.openSettings('raccourcis') },
    ];
  }

  // Menu vidéo : résolution, images/s, qualité
  let videoOpen = $state(false);
  const resLabel = $derived(c.video.resolution === 'native' ? 'Native' : `${c.video.resolution}p`);

  let saving = $state(false);
  async function clip() {
    saving = true;
    const p = await app.run<string>('moteur.clip', { secondes: 0 });
    saving = false;
    if (p) app.libraryVersion++;
  }
  const mic = $derived(c.audio.sources.find((x) => x.kind === 'inputDevice' && x.enabled));
</script>

<header class="titlebar">
  <div class="brand drag"><img src="./logo.png" alt="" width="24" height="24" /></div>

  <div class="controls">
    <MenuButton items={statusItems} label="Capture">
      <span class="dot {status.cls}"></span><span class="st {status.cls}">{status.text}</span>
    </MenuButton>
    <MenuButton items={clipItems} label="Durée du clip" title="Touche et durée du clip">
      {#if clipKey}<Kbd keys={clipKey} />{/if}<span>Clip {human(clipSecs)}</span>
    </MenuButton>
    <div class="vm">
      <button class="mb" class:open={videoOpen} onclick={() => (videoOpen = !videoOpen)} aria-expanded={videoOpen} aria-label="Qualité vidéo">
        <span>{resLabel}</span><span>{c.video.fps}fps</span><ChevronDown size={15} strokeWidth={1.75} class="chev" />
      </button>
      {#if videoOpen}
        <div class="catcher" onpointerdown={() => (videoOpen = false)} role="presentation"></div>
        <div class="vpanel" transition:fly={{ y: -4, duration: 140 }}>
          <div class="vrow"><span>Résolution</span>
            <Segmented bind:value={c.video.resolution} size="sm" onchange={save} label="Résolution" options={[{ value: 'native', label: 'Native' }, { value: '1440', label: '1440p' }, { value: '1080', label: '1080p' }, { value: '720', label: '720p' }]} /></div>
          <div class="vrow"><span>Images par seconde</span>
            <Segmented bind:value={c.video.fps} size="sm" onchange={save} label="Images par seconde" options={[30, 60, 120, 144, 240].map((v) => ({ value: v, label: String(v) }))} /></div>
          <div class="vrow"><span>Qualité</span>
            <Segmented bind:value={c.video.preset} size="sm" onchange={save} label="Qualité" options={[{ value: 'light', label: 'Léger' }, { value: 'balanced', label: 'Équilibré' }, { value: 'max', label: 'Élevé' }]} /></div>
          <button class="vmore" onclick={() => { videoOpen = false; app.openSettings('video'); }}>Codec, encodeur, débit…</button>
        </div>
      {/if}
    </div>
  </div>

  <div class="spacer drag"></div>

  <div class="actions">
    {#if app.update?.statut === 'pret'}
      <button class="updbtn" onclick={() => app.installUpdate()} title="Installer ZunClip {app.update.nouvelle} : ZunClip se ferme et se relance tout seul">
        <RefreshCw size={14} strokeWidth={2} />Faire la mise à jour
      </button>
    {/if}
    <button class="clipbtn" disabled={!running || saving} onclick={clip} title={clipKey ? `Clipper (${clipKey})` : 'Clipper'}>
      {#if saving}<LoaderCircle size={15} class="spin" />{:else}<Download size={15} strokeWidth={2} />{/if}Clipper
    </button>
    <button class="icon" class:rec={s?.recording} onclick={() => app.run('moteur.enregistrement')} title={s?.recording ? "Arrêter l'enregistrement" : 'Enregistrer (vidéo longue)'} aria-label="Enregistrer">
      {#if s?.recording}<Square size={14} fill="currentColor" strokeWidth={0} />{:else}<Circle size={15} fill="var(--rec)" strokeWidth={0} />{/if}
    </button>
    {#if mic}
      <button class="icon" class:muted-mic={s?.micMuted} onclick={() => call('moteur.micro')} title={s?.micMuted ? 'Réactiver le micro' : 'Couper le micro'} aria-label="Micro">
        {#if s?.micMuted}<MicOff size={17} strokeWidth={1.6} />{:else}<Mic size={17} strokeWidth={1.6} />{/if}
      </button>
    {/if}
    <ExportQueue down />
    <QuickSettings down />
  </div>

  <div class="win">
    <button onclick={() => call('fenetre.reduire')} aria-label="Réduire" title="Réduire">
      <svg width="10" height="10" viewBox="0 0 10 10"><path d="M0 5h10" stroke="currentColor" stroke-width="1" /></svg>
    </button>
    <button onclick={() => call('fenetre.agrandir')} aria-label={maximized ? 'Restaurer' : 'Agrandir'} title={maximized ? 'Restaurer' : 'Agrandir'}>
      {#if maximized}
        <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="currentColor" stroke-width="1"><rect x="0.5" y="2.5" width="7" height="7" rx="1" /><path d="M2.5 2.5V1.5a1 1 0 0 1 1-1h5a1 1 0 0 1 1 1v5a1 1 0 0 1-1 1h-1" /></svg>
      {:else}
        <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="currentColor" stroke-width="1"><rect x="0.5" y="0.5" width="9" height="9" rx="1" /></svg>
      {/if}
    </button>
    <button class="close" onclick={() => call('fenetre.fermer')} aria-label="Fermer" title="Fermer (ZunClip reste actif près de l'horloge)">
      <svg width="10" height="10" viewBox="0 0 10 10"><path d="M0.5 0.5l9 9M9.5 0.5l-9 9" stroke="currentColor" stroke-width="1" /></svg>
    </button>
  </div>
</header>

<style>
  .titlebar { grid-column: 1 / -1; height: 56px; display: flex; align-items: center; background: var(--bg); user-select: none; }
  .drag { app-region: drag; -webkit-app-region: drag; align-self: stretch; }
  .brand { width: 72px; display: grid; place-items: center; flex: none; }
  .controls { display: flex; align-items: center; gap: 4px; min-width: 0; }
  .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--text-3); flex: none; }
  .dot.ok { background: var(--accent); }
  .dot.rec { background: var(--rec); animation: pulse 1.6s ease-in-out infinite; }
  .dot.warn { background: var(--warn); }
  @keyframes pulse { 50% { opacity: 0.35; } }
  .st { max-width: 220px; overflow: hidden; text-overflow: ellipsis; }
  .st.muted { color: var(--text-2); }
  .st.rec { color: var(--rec); }
  .st.warn { color: var(--warn); }
  .vm { position: relative; }
  .mb { display: flex; align-items: center; gap: 8px; height: 36px; padding: 0 10px; border-radius: var(--r); color: var(--text); font-weight: 500; white-space: nowrap; }
  .mb:hover, .mb.open { background: var(--raised); }
  .mb :global(.chev) { color: var(--text-3); }
  .catcher { position: fixed; inset: 0; z-index: 60; }
  .vpanel { position: absolute; top: 44px; left: 0; z-index: 61; width: 380px; padding: 10px 12px; display: flex; flex-direction: column; gap: 10px; background: var(--raised); border: 1px solid var(--line-strong); border-radius: var(--r-lg); box-shadow: 0 10px 28px rgba(0, 0, 0, 0.4); }
  .vrow { display: flex; align-items: center; justify-content: space-between; gap: 12px; }
  .vrow > span { color: var(--text-2); font-size: 12px; }
  .vmore { align-self: flex-start; font-size: 12px; color: var(--text-2); padding-top: 2px; }
  .vmore:hover { color: var(--text); }
  .spacer { flex: 1; min-width: 24px; }
  .actions { display: flex; align-items: center; gap: 4px; padding-right: 8px; }
  .clipbtn { display: flex; align-items: center; gap: 8px; height: 34px; padding: 0 14px; border-radius: var(--r); background: var(--accent); color: var(--accent-ink); font-weight: 600; margin-right: 4px; }
  .clipbtn:hover:not(:disabled) { background: var(--accent-hover); }
  .clipbtn:disabled { opacity: 0.4; cursor: not-allowed; }
  .updbtn { display: flex; align-items: center; gap: 7px; height: 34px; padding: 0 12px; border-radius: var(--r); border: 1px solid color-mix(in srgb, var(--accent) 55%, transparent); color: var(--accent); font-weight: 600; margin-right: 6px; white-space: nowrap; }
  .updbtn:hover { background: color-mix(in srgb, var(--accent) 12%, transparent); }
  .icon { width: 34px; height: 34px; display: grid; place-items: center; border-radius: var(--r); color: var(--text-2); }
  .icon:hover { background: var(--raised); color: var(--text); }
  .icon.rec { background: var(--rec); color: #fff; }
  .muted-mic { color: var(--rec); }
  .win { display: flex; align-self: stretch; }
  .win button { width: 46px; display: grid; place-items: center; color: var(--text-2); transition: background var(--t-fast) linear, color var(--t-fast) linear; }
  .win button:hover { background: var(--raised); color: var(--text); }
  .win .close:hover { background: #c42b1c; color: #fff; }
  @media (max-width: 1100px) { .st { max-width: 120px; } }
</style>
