<script lang="ts">
  // Réglages rapides : durée des clips, durée gardée en mémoire, qualité, images/s et résolution,
  // accessibles d'un clic depuis la barre du bas. Chaque changement s'applique immédiatement.
  import { app } from '../lib/app.svelte';
  import { bytes, duration } from '../lib/format';
  import Segmented from './ui/Segmented.svelte';
  import Select from './ui/Select.svelte';
  import Toggle from './ui/Toggle.svelte';
  import Kbd from './ui/Kbd.svelte';
  import { call } from '../lib/bridge';
  import { SlidersHorizontal, X } from '@lucide/svelte';
  import { fly } from 'svelte/transition';

  let { down = false }: { down?: boolean } = $props();
  let open = $state(false);
  const c = $derived(app.config);
  const save = () => app.queueSave();

  const clipChoices = [10, 15, 30, 45, 60, 90, 120, 180, 300, 600];
  const bufferChoices = [30, 60, 120, 180, 300, 600, 900, 1200];
  const human = (s: number) => (s < 60 ? `${s} s` : s % 60 ? duration(s) : `${s / 60} min`);

  let customClip = $state(0);
  $effect(() => { customClip = c.buffer.defaultClipSeconds; });

  /** Durée de clip : le buffer est agrandi si besoin (un clip ne peut pas dépasser ce qui est gardé). */
  function setClip(s: number) {
    s = Math.max(5, Math.min(1200, Math.round(s)));
    c.buffer.defaultClipSeconds = s;
    if (c.buffer.durationSeconds < s) c.buffer.durationSeconds = bufferChoices.find((b) => b >= s) ?? 1200;
    save();
  }
  function setBuffer(s: number) {
    c.buffer.durationSeconds = s;
    if (c.buffer.defaultClipSeconds > s) c.buffer.defaultClipSeconds = s;
    save();
  }
  const perSecond = $derived((app.state?.bufferEstimate.perMinute ?? 120e6) / 60);
  const quality = [
    { value: 'light', label: 'Léger', hint: 'Petits fichiers, parfait pour Discord' },
    { value: 'balanced', label: 'Équilibré', hint: 'Net en jeu, taille raisonnable' },
    { value: 'max', label: 'Max', hint: 'Très haute qualité, fichiers lourds' },
  ];
  function key(e: KeyboardEvent) { if (e.key === 'Escape' && open && capturing === null) open = false; }

  // ── Raccourcis : clic sur la touche, puis appui sur la nouvelle combinaison (clavier, souris, manette) ──
  const shortcuts = [
    { action: 'saveClip', label: 'Sauvegarder un clip' },
    { action: 'toggleRecording', label: 'Enregistrer' },
    { action: 'screenshot', label: "Capture d'écran" },
  ] as const;
  let capturing = $state<string | null>(null);
  const binding = (action: string) => c.hotkeys.find((h) => h.action === action && (action !== 'saveClip' || !h.seconds));
  async function change(action: string) {
    let h = binding(action);
    if (!h) { c.hotkeys = [...c.hotkeys, { action: action as any, keys: '', seconds: 0, enabled: true }]; h = binding(action)!; }
    capturing = action;
    const k = await call<string | null>('raccourci.capturer');
    capturing = null;
    if (!k) return;
    const other = c.hotkeys.find((x) => x !== h && x.enabled && x.keys === k);
    if (other) { app.toast('warning', `${k} est déjà utilisé par un autre raccourci de ZunClip.`); return; }
    h.keys = k; h.enabled = true;
    app.toast('success', `Nouveau raccourci : ${k}`);
    save();
  }
  const conflicts = $derived(app.state?.conflicts ?? []);
</script>

<svelte:window onkeydown={key} />

<div class="wrap">
  <button class="btn" class:on={open} onclick={() => (open = !open)} title="Réglages rapides" aria-label="Réglages rapides" aria-expanded={open}>
    <SlidersHorizontal size={17} strokeWidth={1.6} />
  </button>
  {#if open}
    <div class="panel" class:down transition:fly={{ y: down ? -6 : 6, duration: 160 }} role="dialog" aria-label="Réglages rapides">
      <header>
        <h3>Réglages rapides</h3>
        <button class="x" onclick={() => (open = false)} aria-label="Fermer"><X size={14} /></button>
      </header>

      <section>
        <div class="label"><span>Durée d'un clip</span><span class="num val">{c.buffer.defaultClipSeconds ? human(c.buffer.defaultClipSeconds) : 'Tout le buffer'}</span></div>
        <p class="hint">Ce que garde le raccourci quand tu appuies dessus.</p>
        <div class="chips">
          {#each clipChoices as s}
            <button class="chip num" class:on={c.buffer.defaultClipSeconds === s} onclick={() => setClip(s)}>{human(s)}</button>
          {/each}
          <button class="chip" class:on={c.buffer.defaultClipSeconds === 0} onclick={() => { c.buffer.defaultClipSeconds = 0; save(); }}>Tout</button>
        </div>
        <label class="custom">
          <span class="muted">Autre durée</span>
          <input class="num" type="number" min="5" max="1200" bind:value={customClip} onchange={() => setClip(customClip)} aria-label="Durée en secondes" />
          <span class="muted">secondes</span>
        </label>
      </section>

      <section>
        <div class="label"><span>Durée gardée en mémoire</span><span class="num val">{human(c.buffer.durationSeconds)}</span></div>
        <p class="hint">Le maximum que tu peux sauvegarder après coup. Environ <span class="num">{bytes(perSecond * c.buffer.durationSeconds)}</span> de {c.buffer.storage === 'ram' ? 'mémoire vive' : 'disque'}.</p>
        <div class="chips">
          {#each bufferChoices as s}
            <button class="chip num" class:on={c.buffer.durationSeconds === s} onclick={() => setBuffer(s)}>{human(s)}</button>
          {/each}
        </div>
      </section>

      <section>
        <div class="label"><span>Qualité</span></div>
        <div class="qual">
          {#each quality as q}
            <button class="q" class:on={c.video.preset === q.value} onclick={() => { c.video.preset = q.value as any; save(); }}>
              <span class="ql">{q.label}</span><span class="qh">{q.hint}</span>
            </button>
          {/each}
        </div>
        <div class="row">
          <span class="muted">Images par seconde</span>
          <Segmented bind:value={c.video.fps} size="sm" onchange={save} label="Images par seconde" options={[30, 60, 120, 144].map((v) => ({ value: v, label: String(v) }))} />
        </div>
        <div class="row">
          <span class="muted">Résolution</span>
          <Select bind:value={c.video.resolution} width="150px" onchange={save} label="Résolution" options={[
            { value: 'native', label: 'Native' }, { value: '1440', label: '1440p' }, { value: '1080', label: '1080p' }, { value: '720', label: '720p' }]} />
        </div>
      </section>

      <section>
        <div class="label"><span>Raccourcis</span></div>
        <p class="hint">Clique sur une touche puis appuie sur la combinaison voulue : clavier, boutons de souris ou manette.</p>
        {#each shortcuts as sc}
          {@const h = binding(sc.action)}
          <div class="hk" class:off={!h?.enabled}>
            <span>{sc.label}</span>
            <button class="keys" class:capturing={capturing === sc.action} onclick={() => change(sc.action)} aria-label="Changer le raccourci : {sc.label}">
              {#if capturing === sc.action}<span class="wait">Appuie sur une touche…</span>{:else}<Kbd keys={h?.keys ?? ''} />{/if}
            </button>
            <Toggle checked={!!h?.enabled && !!h?.keys} label="Activer : {sc.label}" disabled={!h?.keys}
              onchange={(v) => { const b = binding(sc.action); if (b) { b.enabled = v; save(); } }} />
          </div>
          {#if h?.enabled && conflicts.some((x) => x.startsWith(h.keys))}<p class="warn">{h.keys} est déjà pris par un autre logiciel : choisis-en un autre.</p>{/if}
        {/each}
      </section>

      <footer>
        <button class="link" onclick={() => { open = false; app.openSettings('buffer'); }}>Tous les réglages</button>
        <button class="link" onclick={() => { open = false; app.openSettings('raccourcis'); }}>Tous les raccourcis</button>
      </footer>
    </div>
  {/if}
</div>

<style>
  .wrap { position: relative; }
  .panel.down { bottom: auto; top: 44px; }
  .btn { width: 32px; height: 32px; border-radius: var(--r); display: grid; place-items: center; color: var(--text-2); }
  .btn:hover, .btn.on { background: var(--raised); color: var(--text); }
  .panel { position: absolute; right: 0; bottom: 44px; width: 400px; max-height: calc(100vh - 100px); overflow: auto; background: var(--surface); border: 1px solid var(--line-strong); border-radius: var(--r-lg); z-index: 30; }
  header { display: flex; justify-content: space-between; align-items: center; padding: 12px 16px; border-bottom: 1px solid var(--line); }
  .x { width: 24px; height: 24px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .x:hover { color: var(--text); background: var(--raised); }
  section { padding: 14px 16px; border-top: 1px solid var(--line); display: flex; flex-direction: column; gap: 8px; }
  header + section { border-top: 0; }
  .label { display: flex; justify-content: space-between; font-weight: 500; }
  .val { color: var(--accent); font-weight: 500; }
  .hint { font-size: 12px; color: var(--text-2); margin-top: -4px; }
  .chips { display: flex; flex-wrap: wrap; gap: 6px; }
  .chip { height: 28px; padding: 0 10px; border-radius: var(--r); border: 1px solid var(--line); background: var(--bg); color: var(--text-2); font-size: 12px; transition: border-color var(--t-fast) var(--ease), color var(--t-fast) var(--ease); }
  .chip:hover { color: var(--text); border-color: var(--line-strong); }
  .chip.on { border-color: var(--accent); color: var(--text); background: var(--accent-soft); }
  .custom { display: flex; align-items: center; gap: 8px; font-size: 12px; }
  .custom input { width: 72px; height: 28px; padding: 0 8px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; }
  .custom input:focus { border-color: var(--line-strong); }
  .qual { display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; }
  .q { display: flex; flex-direction: column; gap: 2px; text-align: left; padding: 8px 10px; border-radius: var(--r); border: 1px solid var(--line); background: var(--bg); }
  .q:hover { border-color: var(--line-strong); }
  .q.on { border-color: var(--accent); background: var(--accent-soft); }
  .ql { font-weight: 500; }
  .qh { font-size: 11px; color: var(--text-2); line-height: 1.35; }
  .row { display: flex; justify-content: space-between; align-items: center; }
  footer { padding: 10px 16px; border-top: 1px solid var(--line); display: flex; justify-content: space-between; }
  .hk { display: grid; grid-template-columns: 1fr 170px auto; align-items: center; gap: 10px; }
  .hk.off > span:first-child { opacity: 0.55; }
  .keys { height: 30px; display: flex; align-items: center; padding: 0 8px; border-radius: var(--r); border: 1px solid var(--line); background: var(--bg); transition: border-color var(--t-fast) var(--ease); }
  .keys:hover { border-color: var(--line-strong); }
  .keys.capturing { border-color: var(--accent); }
  .wait { color: var(--accent); font-size: 12px; }
  .warn { color: var(--warn); font-size: 12px; margin-top: -4px; }
  .link { color: var(--text-2); font-size: 12px; }
  .link:hover { color: var(--text); }
</style>
