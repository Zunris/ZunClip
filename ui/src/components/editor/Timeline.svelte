<script lang="ts">
  // Ligne de temps : règle, morceaux vidéo (vignettes, poignées de découpe), une piste par source audio
  // (forme d'onde), et une piste pour les textes, flous, zooms et sous-titres.
  import type { EditorState } from '../../lib/editor.svelte';
  import { segDuration } from '../../lib/editor.svelte';
  import { timecode } from '../../lib/format';
  import { ZoomIn, ZoomOut } from '@lucide/svelte';

  let { ed, markIn, markOut }: { ed: EditorState; markIn: number | null; markOut: number | null } = $props();

  const GUTTER = 132;
  let scroller: HTMLDivElement;
  let vw = $state(800);
  let scrollX = $state(0);
  const base = $derived(Math.max(4, (vw - GUTTER - 24) / Math.max(1, ed.duration)));
  const pps = $derived(base * ed.zoom);
  const totalW = $derived(ed.duration * pps);
  const segs = $derived(ed.project.segments.map((s, i) => ({ s, i, start: ed.segmentStart(i), d: segDuration(s) })));

  // Graduations adaptées au zoom
  const tickStep = $derived([0.1, 0.25, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600].find((s) => s * pps >= 72) ?? 600);
  const ticks = $derived.by(() => {
    const out: number[] = [];
    const t0 = Math.floor(scrollX / pps / tickStep) * tickStep;
    for (let t = t0; t <= Math.min(ed.duration, (scrollX + vw) / pps); t += tickStep) out.push(Math.round(t * 1000) / 1000);
    return out;
  });
  const label = (t: number) => (tickStep < 1 ? timecode(t) : `${Math.floor(t / 60)}:${String(Math.floor(t % 60)).padStart(2, '0')}`);

  // Suivi du curseur pendant la lecture
  $effect(() => {
    const x = ed.time * pps;
    if (ed.playing && scroller && (x < scroller.scrollLeft || x > scroller.scrollLeft + vw - GUTTER - 40)) scroller.scrollLeft = x - 40;
  });

  function seekAt(e: PointerEvent) {
    const r = scroller.getBoundingClientRect();
    ed.time = Math.max(0, Math.min(ed.duration, (e.clientX - r.left + scroller.scrollLeft) / pps));
  }
  let scrubbing = false;
  // ── Hauteur de la ligne de temps : tout afficher par défaut, réglable avec la poignée (mémorisée) ──
  const ROWS = { ruler: 28, video: 56, audio: 38, fx: 36, scrollbar: 14, handle: 8 };
  const needed = $derived(ROWS.handle + ROWS.ruler + ROWS.video + ed.project.tracks.length * ROWS.audio + ROWS.fx + ROWS.scrollbar + 2);
  let userH = $state<number | null>(Number(localStorage.getItem('hauteur-ligne-temps')) || null);
  const maxH = () => Math.max(160, Math.round(window.innerHeight * 0.7));
  const height = $derived(Math.min(maxH(), Math.max(120, userH ?? needed)));
  let resize: { y: number; h: number } | null = null;
  function resizeStart(e: PointerEvent) { (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId); resize = { y: e.clientY, h: height }; }
  function resizeMove(e: PointerEvent) { if (resize) userH = Math.min(maxH(), Math.max(120, resize.h - (e.clientY - resize.y))); }
  function resizeEnd() { if (resize && userH) localStorage.setItem('hauteur-ligne-temps', String(Math.round(userH))); resize = null; }
  function resetHeight() { userH = null; localStorage.removeItem('hauteur-ligne-temps'); }

  function wheel(e: WheelEvent) {
    if (!e.ctrlKey) return;
    e.preventDefault();
    const r = scroller.getBoundingClientRect();
    const at = (e.clientX - r.left + scroller.scrollLeft) / pps;
    ed.zoom = Math.max(1, Math.min(200, ed.zoom * (e.deltaY < 0 ? 1.25 : 0.8)));
    queueMicrotask(() => { scroller.scrollLeft = at * base * ed.zoom - (e.clientX - r.left); });
  }

  // ── Découpe par glisser des bords d'un morceau ──
  type Drag = { kind: 'in' | 'out' | 'item' | 'item-start' | 'item-end'; index: number; list?: 'texts' | 'blurs' | 'captions' | 'zooms'; x0: number; a: number; b: number };
  let drag: Drag | null = null;
  function begin(e: PointerEvent, d: Omit<Drag, 'x0'>) {
    e.stopPropagation();
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    drag = { ...d, x0: e.clientX };
  }
  function move(e: PointerEvent) {
    if (scrubbing) { seekAt(e); return; }
    if (!drag) return;
    const d = drag;
    const dt = (e.clientX - d.x0) / pps;
    if (d.kind === 'in' || d.kind === 'out') {
      ed.change((p) => {
        const s = p.segments[d.index];
        const sp = s.speed || 1;
        if (d.kind === 'in') s.in = Math.max(0, Math.min(s.out - 0.1, d.a + dt * sp));
        else s.out = Math.min(ed.media.duration || d.b + 9999, Math.max(s.in + 0.1, d.b + dt * sp));
      }, `trim-${d.kind}-${d.index}`);
    } else if (d.list) {
      const list = d.list;
      ed.change((p) => {
        const it: any = (p as any)[list][d.index];
        if (list === 'zooms') { it.time = Math.max(0, Math.min(ed.duration, d.a + dt)); return; }
        const len = d.b - d.a;
        if (d.kind === 'item') { it.start = Math.max(0, Math.min(ed.duration - len, d.a + dt)); it.end = it.start + len; }
        if (d.kind === 'item-start') it.start = Math.max(0, Math.min(it.end - 0.2, d.a + dt));
        if (d.kind === 'item-end') it.end = Math.min(ed.duration, Math.max(it.start + 0.2, d.b + dt));
      }, `move-${list}-${d.index}-${d.kind}`);
    }
  }
  function end() { drag = null; scrubbing = false; }

  // ── Formes d'onde (dessinées pour la zone visible seulement) ──
  function waveform(node: HTMLCanvasElement, track: number) {
    const draw = () => {
      const peaks = ed.waveforms[track];
      const w = vw - GUTTER, h = 32, dpr = window.devicePixelRatio || 1;
      node.width = Math.max(1, Math.round(w * dpr)); node.height = h * dpr;
      node.style.width = `${w}px`;
      const ctx = node.getContext('2d')!;
      ctx.clearRect(0, 0, node.width, node.height);
      if (!peaks?.length) return;
      const tr = ed.project.tracks.find((t) => t.index === track);
      // couleur explicite : une couleur CSS calculée (color-mix) n'est pas comprise par le canevas
      const root = getComputedStyle(document.documentElement);
      const color = (tr?.enabled ?? true) ? root.getPropertyValue('--accent').trim() : root.getPropertyValue('--line-strong').trim();
      ctx.fillStyle = color;
      const dur = ed.media.duration || 1;
      for (let px = 0; px < w; px++) {
        const t = (scrollX + px) / pps;
        if (t > ed.duration) break;
        const { source } = ed.locate(t);
        const v = peaks[Math.min(peaks.length - 1, Math.floor((source / dur) * peaks.length))] * (tr?.volume ?? 1);
        const bar = Math.max(1, Math.min(1, v) * (h - 6) * dpr);
        ctx.fillRect(px * dpr, (h * dpr - bar) / 2, Math.max(1, dpr * 0.8), bar);
      }
    };
    $effect(() => { const tr0 = ed.project.tracks.find((t) => t.index === track); void [ed.waveforms[track], scrollX, pps, vw, JSON.stringify(ed.project.segments), tr0?.volume, tr0?.enabled]; draw(); });
    return {};
  }

  const overlays = $derived([
    ...ed.project.texts.map((t, i) => ({ list: 'texts' as const, i, a: t.start, b: t.end, label: t.text || 'Texte', cls: 'text' })),
    ...ed.project.blurs.map((b, i) => ({ list: 'blurs' as const, i, a: b.start, b: b.end, label: 'Flou', cls: 'blur' })),
    ...ed.project.captions.map((c, i) => ({ list: 'captions' as const, i, a: c.start, b: c.end, label: c.text, cls: 'cap' })),
  ]);
  const selKind = (list: string) => ({ texts: 'text', blurs: 'blur', captions: 'caption', zooms: 'zoom' } as any)[list];
  const sel = (list: string, i: number) => ed.selection?.kind === selKind(list) && ed.selection?.index === i;
</script>

<div class="timeline" bind:clientWidth={vw} style:height="{height}px">
  <div class="handle" onpointerdown={resizeStart} onpointermove={resizeMove} onpointerup={resizeEnd} ondblclick={resetHeight}
    role="separator" aria-orientation="horizontal" aria-label="Hauteur de la ligne de temps" title="Glisser pour agrandir ou réduire (double-clic : tout afficher)"><span></span></div>
  <div class="vs">
  <div class="gutter">
    <div class="g-ruler">
      <button class="z" onclick={() => (ed.zoom = Math.max(1, ed.zoom / 1.5))} aria-label="Dézoomer"><ZoomOut size={13} /></button>
      <button class="z" onclick={() => (ed.zoom = Math.min(200, ed.zoom * 1.5))} aria-label="Zoomer"><ZoomIn size={13} /></button>
    </div>
    <div class="g-row video">Vidéo</div>
    {#each ed.project.tracks as t (t.index)}
      <div class="g-row audio" class:off={!t.enabled} title={t.name}>
        <input type="checkbox" checked={t.enabled} aria-label="Activer {t.name}" onchange={(e) => ed.change((p) => (p.tracks.find((x) => x.index === t.index)!.enabled = (e.target as HTMLInputElement).checked))} />
        <span>{t.name}</span>
      </div>
    {/each}
    <div class="g-row fx">Texte et effets</div>
  </div>

  <div class="lanes" bind:this={scroller} onscroll={() => (scrollX = scroller.scrollLeft)} onwheel={wheel}
    onpointermove={move} onpointerup={end} role="presentation">
    <div class="content" style:width="{Math.max(totalW + 24, vw - GUTTER)}px">
      <div class="ruler" onpointerdown={(e) => { scrubbing = true; (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId); seekAt(e); }} role="presentation">
        {#each ticks as t}<span class="tick num" style:left="{t * pps}px">{label(t)}</span>{/each}
      </div>

      <div class="lane video">
        {#each segs as { s, i, start, d } (i)}
          {@const fs = ed.filmstrip}
          <div class="seg" class:sel={ed.selection?.kind === 'segment' && ed.selection.index === i}
            style:left="{start * pps}px" style:width="{d * pps}px"
            style:background-image={fs ? `url(${fs.url})` : 'none'}
            style:background-size={fs ? `${(ed.media.duration * pps) / (s.speed || 1)}px 100%` : ''}
            style:background-position={fs ? `${(-s.in * pps) / (s.speed || 1)}px 0` : ''}
            onpointerdown={(e) => { if (!(e.target as HTMLElement).classList.contains('trim')) { ed.selection = { kind: 'segment', index: i }; } }} role="presentation">
            <span class="trim l" onpointerdown={(e) => { ed.selection = { kind: 'segment', index: i }; begin(e, { kind: 'in', index: i, a: s.in, b: s.out }); }} role="presentation"></span>
            {#if (s.speed ?? 1) !== 1 || s.speedEnd}<span class="badge num">{s.speedEnd && s.speedEnd !== s.speed ? `${s.speed}× → ${s.speedEnd}×` : `${s.speed}×`}</span>{/if}
            <span class="trim r" onpointerdown={(e) => { ed.selection = { kind: 'segment', index: i }; begin(e, { kind: 'out', index: i, a: s.in, b: s.out }); }} role="presentation"></span>
          </div>
        {/each}
      </div>

      {#each ed.project.tracks as t (t.index)}
        <div class="lane audio" class:off={!t.enabled}>
          {#key ed.waveforms[t.index]}<canvas class="wave" use:waveform={t.index} style:left="{scrollX}px"></canvas>{/key}
          {#each segs as { start }}<span class="cut" style:left="{start * pps}px"></span>{/each}
        </div>
      {/each}

      <div class="lane fx">
        {#each overlays as o (o.list + o.i)}
          <div class="item {o.cls}" class:sel={sel(o.list, o.i)} style:left="{o.a * pps}px" style:width="{Math.max(6, (o.b - o.a) * pps)}px"
            onpointerdown={(e) => { ed.selection = { kind: selKind(o.list), index: o.i }; begin(e, { kind: 'item', index: o.i, list: o.list, a: o.a, b: o.b }); }} role="presentation">
            <span class="ie l" onpointerdown={(e) => begin(e, { kind: 'item-start', index: o.i, list: o.list, a: o.a, b: o.b })} role="presentation"></span>
            <span class="il">{o.label}</span>
            <span class="ie r" onpointerdown={(e) => begin(e, { kind: 'item-end', index: o.i, list: o.list, a: o.a, b: o.b })} role="presentation"></span>
          </div>
        {/each}
        {#each ed.project.zooms as z, i}
          <span class="key" class:sel={sel('zooms', i)} style:left="{z.time * pps}px" title="Zoom ×{z.zoom}"
            onpointerdown={(e) => { ed.selection = { kind: 'zoom', index: i }; begin(e, { kind: 'item', index: i, list: 'zooms', a: z.time, b: z.time }); }} role="presentation"></span>
        {/each}
      </div>

      {#if markIn != null || markOut != null}
        <div class="range" style:left="{(markIn ?? 0) * pps}px" style:width="{((markOut ?? ed.duration) - (markIn ?? 0)) * pps}px"></div>
      {/if}
      <div class="playhead" style:left="{ed.time * pps}px"><span class="cap"></span></div>
    </div>
  </div>
  </div>
</div>

<style>
  .timeline { flex: none; display: flex; flex-direction: column; border-top: 1px solid var(--line); background: var(--bg); min-height: 120px; }
  /* Poignée : agrandir / réduire la ligne de temps */
  .handle { flex: none; height: 8px; cursor: ns-resize; display: grid; place-items: center; touch-action: none; }
  .handle span { width: 40px; height: 3px; border-radius: 2px; background: var(--line-strong); transition: background var(--t-fast); }
  .handle:hover span { background: var(--text-3); }
  /* Noms des pistes et pistes défilent ensemble verticalement ; seules les pistes défilent horizontalement */
  .vs { flex: 1; min-height: 0; display: grid; grid-template-columns: 132px 1fr; align-items: start; overflow-y: auto; overflow-x: hidden; }
  .gutter { border-right: 1px solid var(--line); background: var(--surface); display: flex; flex-direction: column; }
  .g-ruler { height: 28px; display: flex; align-items: center; gap: 2px; padding: 0 6px; border-bottom: 1px solid var(--line); }
  .z { width: 24px; height: 22px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .z:hover { color: var(--text); background: var(--raised); }
  .g-row { display: flex; align-items: center; gap: 6px; padding: 0 10px; font-size: 12px; color: var(--text-2); border-bottom: 1px solid var(--line); white-space: nowrap; overflow: hidden; }
  .g-row span { overflow: hidden; text-overflow: ellipsis; }
  .g-row.video { height: 56px; }
  .g-row.audio { height: 38px; }
  .g-row.fx { height: 36px; }
  .g-row.off span { opacity: 0.5; }
  .g-row input { accent-color: var(--accent); margin: 0; flex: none; }

  .lanes { position: relative; overflow-x: auto; overflow-y: hidden; min-width: 0; }
  .content { position: relative; min-height: 100%; }
  .ruler { position: relative; height: 28px; border-bottom: 1px solid var(--line); cursor: text; }
  .tick { position: absolute; top: 0; height: 100%; padding: 6px 0 0 4px; font-size: 10px; color: var(--text-3); border-left: 1px solid var(--line-strong); white-space: nowrap; }
  .lane { position: relative; border-bottom: 1px solid var(--line); }
  .lane.video { height: 56px; }
  .lane.audio { height: 38px; }
  .wave { opacity: 0.75; }
  .lane.fx { height: 36px; }
  .seg {
    position: absolute; top: 6px; bottom: 6px; border-radius: var(--r-sm); background-color: var(--raised); background-repeat: no-repeat;
    box-shadow: inset 0 0 0 1px var(--line-strong); overflow: hidden; cursor: pointer;
  }
  .seg.sel { box-shadow: inset 0 0 0 2px var(--accent); }
  .trim { position: absolute; top: 0; bottom: 0; width: 8px; cursor: ew-resize; background: rgba(8, 9, 11, 0.55); opacity: 0; transition: opacity var(--t-fast); }
  .seg:hover .trim, .seg.sel .trim { opacity: 1; }
  .trim.l { left: 0; border-right: 2px solid var(--accent); }
  .trim.r { right: 0; border-left: 2px solid var(--accent); }
  .badge { position: absolute; left: 12px; top: 4px; font-size: 10px; padding: 1px 5px; border-radius: 3px; background: rgba(8, 9, 11, 0.8); color: #eceef1; }
  .wave { position: absolute; top: 3px; height: 32px; color: inherit; }
  .cut { position: absolute; top: 0; bottom: 0; width: 1px; background: var(--line-strong); }
  .item { position: absolute; top: 6px; height: 24px; border-radius: var(--r-sm); display: flex; align-items: center; font-size: 11px; cursor: grab; overflow: hidden; background: var(--raised); box-shadow: inset 0 0 0 1px var(--line-strong); }
  .item.text { background: color-mix(in srgb, var(--text) 10%, var(--raised)); }
  .item.cap { background: color-mix(in srgb, var(--accent) 10%, var(--raised)); }
  .item.sel { box-shadow: inset 0 0 0 2px var(--accent); }
  .il { padding: 0 8px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; flex: 1; }
  .ie { width: 6px; align-self: stretch; cursor: ew-resize; flex: none; }
  .key { position: absolute; top: 11px; width: 12px; height: 12px; margin-left: -6px; transform: rotate(45deg); background: var(--text-2); border-radius: 2px; cursor: grab; }
  .key.sel { background: var(--accent); }
  .range { position: absolute; top: 28px; bottom: 0; background: color-mix(in srgb, var(--accent) 10%, transparent); border-left: 1px solid var(--accent); border-right: 1px solid var(--accent); pointer-events: none; }
  .playhead { position: absolute; top: 0; bottom: 0; width: 1px; background: var(--text); pointer-events: none; }
  .cap { position: absolute; top: 0; left: -5px; width: 11px; height: 10px; background: var(--text); clip-path: polygon(0 0, 100% 0, 50% 100%); }
</style>
