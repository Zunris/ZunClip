<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { call } from '../lib/bridge';
  import { EditorState } from '../lib/editor.svelte';
  import type { Media } from '../lib/types';
  import { timecode } from '../lib/format';
  import Stage from '../components/editor/Stage.svelte';
  import Timeline from '../components/editor/Timeline.svelte';
  import Inspector from '../components/editor/Inspector.svelte';
  import Button from '../components/ui/Button.svelte';
  import { ArrowLeft, Undo2, Redo2, Upload, Play, Pause, SkipBack, SkipForward, Scissors, Trash2, Check, LoaderCircle, Share2 } from '@lucide/svelte';

  let { media }: { media: Media } = $props();
  const ed = new EditorState();
  let loading = $state(true);
  ed.load(media).then(() => (loading = false)).catch((e) => { app.toast('error', e.message); app.screen = 'bibliotheque'; });

  let video = $state<HTMLVideoElement>();
  let markIn = $state<number | null>(null);
  let markOut = $state<number | null>(null);

  // ── Lecture : l'horloge du montage avance, la vidéo source la suit (sauts entre segments, vitesse) ──
  let raf = 0, last = 0, reverse = 0;
  function frame(ts: number) {
    const dt = last ? Math.min(0.1, (ts - last) / 1000) : 0;
    last = ts;
    if (ed.playing) {
      ed.time = Math.min(ed.duration, Math.max(0, ed.time + dt * (reverse ? -reverse : 1)));
      if (ed.time >= ed.duration || (reverse && ed.time <= 0)) { ed.playing = false; reverse = 0; }
    }
    sync();
    raf = requestAnimationFrame(frame);
  }
  function sync() {
    const v = video;
    if (!v || !ed.project) return;
    const { source } = ed.locate(ed.time);
    const want = ed.playing && !reverse;
    const rate = Math.min(4, Math.max(0.25, ed.speedAt(ed.time)));
    if (Math.abs(v.playbackRate - rate) > 0.01) v.playbackRate = rate;
    if (Math.abs(v.currentTime - source) > (want ? 0.2 : 0.01)) v.currentTime = source;
    if (want && v.paused) v.play().catch(() => {});
    if (!want && !v.paused) v.pause();
    syncAudio(v);
  }
  $effect(() => { raf = requestAnimationFrame(frame); return () => cancelAnimationFrame(raf); });
  $effect(() => () => { ed.saveNow(); });

  // ── Audio de l'aperçu : chaque piste est jouée à part (comme à l'export), avec son volume et son bouton muet.
  // La vidéo elle-même est muette : sinon on n'entendrait que la piste Mix, où tout est mélangé.
  let trackAudio = $state<{ index: number; el: HTMLAudioElement }[]>([]);
  $effect(() => {
    if (loading) return;
    let alive = true;
    call<{ index: number; url: string }[]>('projet.pistes-audio', { id: media.id })
      .then((list) => {
        if (!alive || !list.length) return;
        trackAudio = list.map((t) => { const el = new Audio(t.url); el.preload = 'auto'; return { index: t.index, el }; });
      })
      .catch(() => app.toast('warning', "Aperçu : pistes séparées indisponibles, l'aperçu joue la piste Mix."));
    return () => { alive = false; for (const t of trackAudio) { t.el.pause(); t.el.src = ''; } trackAudio = []; };
  });
  /** Volume de la piste à l'instant t du montage (courbe éventuelle), 0 si désactivée. Plafonné à 100 % dans l'aperçu. */
  function trackVolume(index: number, t: number): number {
    const tr = ed.project?.tracks.find((x) => x.index === index);
    if (!tr || !tr.enabled) return 0;
    let v = tr.volume;
    const k = tr.curve;
    if (k.length) {
      if (t <= k[0].time) v *= k[0].value;
      else if (t >= k[k.length - 1].time) v *= k[k.length - 1].value;
      else for (let i = 1; i < k.length; i++) if (t < k[i].time) { const a = k[i - 1], b = k[i]; v *= a.value + ((b.value - a.value) * (t - a.time)) / (b.time - a.time); break; }
    }
    return Math.max(0, Math.min(1, v));
  }
  function syncAudio(v: HTMLVideoElement) {
    if (!trackAudio.length) { v.muted = false; return; }
    v.muted = true;
    for (const t of trackAudio) {
      const el = t.el;
      el.volume = trackVolume(t.index, ed.time);
      if (Math.abs(el.playbackRate - v.playbackRate) > 0.01) el.playbackRate = v.playbackRate;
      const playing = !v.paused;
      // Recalage seulement si l'écart est audible (saut, coupe, début de lecture)
      if (Math.abs(el.currentTime - v.currentTime) > (playing ? 0.12 : 0.02)) el.currentTime = v.currentTime;
      if (playing && el.paused) el.play().catch(() => {});
      if (!playing && !el.paused) el.pause();
    }
  }

  function toggle() { reverse = 0; if (ed.time >= ed.duration - 0.01) ed.time = 0; ed.playing = !ed.playing; }
  function step(frames: number) { ed.playing = false; reverse = 0; ed.time = Math.max(0, Math.min(ed.duration, ed.time + frames / ed.fps)); }

  function keys(e: KeyboardEvent) {
    if (loading || app.exportFor || app.shareFor) return;
    const t = e.target as HTMLElement;
    if (t.closest('input, textarea, select, [contenteditable]')) return;
    const k = e.key.toLowerCase();
    if (e.ctrlKey && k === 'z') { e.preventDefault(); e.shiftKey ? ed.redo() : ed.undo(); return; }
    if (e.ctrlKey && k === 'y') { e.preventDefault(); ed.redo(); return; }
    if (e.ctrlKey && k === 's') { e.preventDefault(); ed.saveNow(); return; }
    if (e.ctrlKey && k === 'e') { e.preventDefault(); openExport(); return; }
    switch (k) {
      case ' ': e.preventDefault(); toggle(); break;
      case 'k': ed.playing = false; reverse = 0; break;
      case 'l': if (ed.playing && !reverse) { /* déjà en lecture */ } reverse = 0; ed.playing = true; break;
      case 'j': reverse = reverse ? Math.min(4, reverse * 2) : 1; ed.playing = true; break;
      case 'arrowleft': case ',': e.preventDefault(); step(e.shiftKey ? -ed.fps : -1); break;
      case 'arrowright': case '.': e.preventDefault(); step(e.shiftKey ? ed.fps : 1); break;
      case 'home': ed.time = 0; break;
      case 'end': ed.time = ed.duration; break;
      case 's': ed.split(); break;
      case 'i': markIn = ed.time; if (markOut != null && markOut <= markIn) markOut = null; break;
      case 'o': markOut = ed.time; if (markIn != null && markIn >= markOut) markIn = null; break;
      case 'delete': case 'backspace':
        if (ed.selection?.kind === 'segment') { if (!ed.removeSegment(ed.selection.index)) app.toast('info', 'Le montage doit garder au moins un morceau.'); }
        else if (ed.selection) deleteSelected();
        break;
      case 'escape': ed.selection = null; markIn = markOut = null; break;
    }
  }
  function deleteSelected() {
    const s = ed.selection;
    if (!s) return;
    ed.change((p) => {
      if (s.kind === 'text') p.texts.splice(s.index, 1);
      if (s.kind === 'blur') p.blurs.splice(s.index, 1);
      if (s.kind === 'zoom') p.zooms.splice(s.index, 1);
      if (s.kind === 'caption') p.captions.splice(s.index, 1);
    });
    ed.selection = null;
  }
  function keepMarked() {
    if (markIn == null && markOut == null) return;
    ed.trimTo(markIn ?? 0, markOut ?? ed.duration);
    markIn = markOut = null;
  }
  function openExport() { ed.saveNow(); app.exportFor = { media: ed.media, project: $state.snapshot(ed.project) }; }
  function openShare() { ed.saveNow(); app.shareFor = { media: ed.media, project: $state.snapshot(ed.project) }; }
</script>

<svelte:window onkeydown={keys} />

<div class="editor">
  <header>
    <Button variant="ghost" icon={ArrowLeft} onclick={() => { ed.saveNow(); app.screen = 'bibliotheque'; }}>Bibliothèque</Button>
    <div class="name">
      {#if !loading}
        <input value={ed.project.name} aria-label="Nom du montage" spellcheck="false"
          onchange={(e) => ed.change((p) => (p.name = (e.target as HTMLInputElement).value))} />
      {/if}
    </div>
    <span class="save faint" aria-live="polite">
      {#if ed.saved === 'saving'}<LoaderCircle size={13} class="spin" /> Enregistrement…{:else if ed.saved === 'ok'}<Check size={13} /> Enregistré{:else}Modifié{/if}
    </span>
    <Button variant="ghost" icon={Undo2} title="Annuler (Ctrl+Z)" disabled={!ed.undoCount} onclick={() => ed.undo()} />
    <Button variant="ghost" icon={Redo2} title="Rétablir (Ctrl+Y)" onclick={() => ed.redo()} />
    <Button icon={Share2} disabled={loading} onclick={openShare}>Partager</Button>
    <Button variant="primary" icon={Upload} disabled={loading} onclick={openExport}>Exporter</Button>
  </header>

  {#if loading}
    <div class="loading"><div class="skeleton" style="width:60%;aspect-ratio:16/9"></div></div>
  {:else}
    <div class="work">
      <div class="center">
        <Stage {ed} bind:video />
        <div class="transport">
          <div class="left">
            <span class="num tc">{timecode(ed.time, ed.fps)}</span>
            <span class="num faint">/ {timecode(ed.duration)}</span>
          </div>
          <div class="mid">
            <Button variant="ghost" icon={SkipBack} title="Image précédente (←)" onclick={() => step(-1)} />
            <button class="play" onclick={toggle} aria-label={ed.playing ? 'Pause (espace)' : 'Lecture (espace)'}>
              {#if ed.playing}<Pause size={18} fill="currentColor" strokeWidth={0} />{:else}<Play size={18} fill="currentColor" strokeWidth={0} />{/if}
            </button>
            <Button variant="ghost" icon={SkipForward} title="Image suivante (→)" onclick={() => step(1)} />
          </div>
          <div class="right">
            {#if markIn != null || markOut != null}
              <span class="marks num faint">{markIn != null ? timecode(markIn) : 'début'} → {markOut != null ? timecode(markOut) : 'fin'}</span>
              <Button size="sm" variant="primary" onclick={keepMarked}>Garder la sélection</Button>
              <Button size="sm" variant="ghost" onclick={() => (markIn = markOut = null)}>Effacer</Button>
            {:else}
              <Button size="sm" variant="ghost" onclick={() => (markIn = ed.time)} title="Début de la sélection (I)">Début</Button>
              <Button size="sm" variant="ghost" onclick={() => (markOut = ed.time)} title="Fin de la sélection (O)">Fin</Button>
            {/if}
            <span class="sep"></span>
            <Button size="sm" variant="ghost" icon={Scissors} title="Couper au curseur (S)" onclick={() => ed.split() || app.toast('info', 'Placez le curseur à l\'intérieur d\'un morceau, loin de ses bords.')}>Couper</Button>
            <Button size="sm" variant="ghost" icon={Trash2} title="Supprimer la sélection (Suppr)" disabled={!ed.selection} onclick={() => keys(new KeyboardEvent('keydown', { key: 'Delete' }))}>Supprimer</Button>
          </div>
        </div>
      </div>
      <Inspector {ed} />
    </div>
    <Timeline {ed} {markIn} {markOut} />
  {/if}
</div>

<style>
  .editor { display: flex; flex-direction: column; height: 100%; min-height: 0; }
  header { display: flex; align-items: center; gap: 6px; height: 44px; padding: 0 8px; border-bottom: 1px solid var(--line); flex: none; }
  .name { flex: 1; display: flex; justify-content: center; }
  .name input { width: min(420px, 100%); text-align: center; font-weight: 600; background: none; border: 1px solid transparent; border-radius: var(--r); height: 30px; outline: none; }
  .name input:hover { border-color: var(--line); }
  .name input:focus { border-color: var(--line-strong); background: var(--surface); }
  .save { display: inline-flex; align-items: center; gap: 6px; font-size: 12px; margin-right: 8px; min-width: 110px; justify-content: flex-end; }
  .loading { flex: 1; display: grid; place-items: center; }
  .work { flex: 1; min-height: 0; display: grid; grid-template-columns: 1fr 340px; }
  .center { display: flex; flex-direction: column; min-width: 0; min-height: 0; }
  .transport { display: grid; grid-template-columns: 1fr auto 1fr; align-items: center; height: 48px; padding: 0 12px; border-top: 1px solid var(--line); background: var(--surface); }
  .left { display: flex; gap: 6px; align-items: baseline; }
  .tc { font-size: 15px; font-weight: 500; }
  .mid { display: flex; align-items: center; gap: 4px; }
  .play { width: 36px; height: 36px; border-radius: 50%; display: grid; place-items: center; background: var(--text); color: var(--bg); transition: transform var(--t-fast) var(--ease); }
  .play:active { transform: scale(0.95); }
  .right { display: flex; align-items: center; justify-content: flex-end; gap: 4px; }
  .marks { font-size: 12px; margin-right: 4px; }
  .sep { width: 1px; height: 16px; background: var(--line-strong); margin: 0 4px; }
</style>
