<script lang="ts">
  // Scène de l'éditeur : l'image est recomposée sur un canevas à chaque image (zoom, zones floutées, recadrage
  // vertical, webcam en haut) pour montrer fidèlement ce que produira l'export. Textes et sous-titres sont
  // superposés en HTML et se déplacent directement à la souris.
  import type { EditorState } from '../../lib/editor.svelte';
  import type { CropMode } from '../../lib/types';
  import Segmented from '../ui/Segmented.svelte';

  let { ed, video = $bindable() }: { ed: EditorState; video?: HTMLVideoElement } = $props();

  let box: HTMLDivElement;
  let canvas: HTMLCanvasElement;
  let bw = $state(0), bh = $state(0);
  let aspect = $state<'16:9' | '9:16'>('16:9');
  // Onglet Vertical : cadre fixe ou « suivre l'action » → image entière avec le cadre 9:16 à déplacer (comme SteelSeries) ;
  // fond flouté ou webcam en haut → aperçu du résultat vertical.
  const framing = $derived(ed.project.vertical.mode === 'center' || ed.project.vertical.mode === 'manual');
  $effect(() => { if (ed.tab === 'vertical') aspect = framing ? '16:9' : '9:16'; });
  const showFrame = $derived(ed.tab === 'vertical' && aspect === '16:9' && framing);

  const srcW = $derived(ed.media.width || 1920), srcH = $derived(ed.media.height || 1080);
  const outAspect = $derived(aspect === '9:16' ? 9 / 16 : srcW / srcH);
  // Cadre affiché (contenu dans la scène, marges de 24 px)
  const frame = $derived.by(() => {
    const W = Math.max(10, bw - 48), H = Math.max(10, bh - 48);
    const w = Math.min(W, H * outAspect), h = w / outAspect;
    return { x: (bw - w) / 2, y: (bh - h) / 2, w, h };
  });

  // ── Courbes : valeur à l'instant t (adoucie entre les clés, comme à l'export) ──
  function curve(keys: { t: number; v: number }[], t: number, smooth = true): number {
    if (!keys.length) return NaN;
    if (t <= keys[0].t) return keys[0].v;
    for (let i = 0; i < keys.length - 1; i++) {
      const a = keys[i], b = keys[i + 1];
      if (t < b.t) { let u = (t - a.t) / Math.max(1e-3, b.t - a.t); if (smooth) u = u * u * (3 - 2 * u); return a.v + (b.v - a.v) * u; }
    }
    return keys[keys.length - 1].v;
  }
  function zoomAt(t: number) {
    const z = [...ed.project.zooms].sort((a, b) => a.time - b.time);
    if (!z.length) return { z: 1, cx: 0.5, cy: 0.5 };
    return { z: Math.max(1, curve(z.map((k) => ({ t: k.time, v: k.zoom })), t)), cx: curve(z.map((k) => ({ t: k.time, v: k.centerX })), t), cy: curve(z.map((k) => ({ t: k.time, v: k.centerY })), t) };
  }
  const cropXAt = (t: number) => { const k = [...ed.project.vertical.cropX].sort((a, b) => a.time - b.time); return k.length ? curve(k.map((x) => ({ t: x.time, v: x.value })), t) : (ed.project.vertical.position ?? 0.5); };
  /** Position horizontale du cadre vertical à l'instant t (0 = gauche, 1 = droite). */
  const posAt = (t: number) => (ed.project.vertical.mode === 'manual' ? cropXAt(t) : (ed.project.vertical.position ?? 0.5));
  /** Largeur du cadre 9:16 en fraction de l'image source. */
  const gwFrac = $derived(Math.min(1, ((9 / 16) * srcH) / srcW));

  // ── Rendu ──
  // Certains environnements (décodage GPU sans relecture possible) rendent un canevas noir :
  // on le détecte, et on affiche alors la vidéo directement (recadrage et zoom en CSS).
  let direct = $state(false);
  let confirmed = false, blackChecks = 0, frameNo = 0;
  /** Vérifie (quelques fois) que le canevas affiché contient bien l'image et pas du noir. */
  function checkCanvas(ctx: CanvasRenderingContext2D, w: number, h: number) {
    if (confirmed || direct || ++frameNo % 15 !== 0) return;
    let sum = 0;
    for (const [px, py] of [[0.25, 0.3], [0.5, 0.5], [0.75, 0.7], [0.4, 0.8], [0.6, 0.2]]) {
      const d = ctx.getImageData(Math.floor(w * px), Math.floor(h * py), 1, 1).data;
      sum += d[0] + d[1] + d[2];
    }
    if (sum > 0) confirmed = true;
    else if (++blackChecks >= 6) direct = true;
  }
  const directStyle = $derived.by(() => {
    if (!direct) return '';
    const t = ed.time;
    const fx = frame.x, fy = frame.y, fw = frame.w, fh = frame.h;
    const clip = `clip-path:inset(${fy}px ${bw - fx - fw}px ${bh - fy - fh}px ${fx}px);`;
    if (aspect === '9:16') {
      const w = fh * (srcW / srcH);
      const x = posAt(t);
      return `left:${fx - (w - fw) * x}px;top:${fy}px;width:${w}px;height:${fh}px;${clip}`;
    }
    const { z, cx, cy } = zoomAt(t);
    const ox = Math.max(0, Math.min(1 - 1 / z, cx - 0.5 / z)), oy = Math.max(0, Math.min(1 - 1 / z, cy - 0.5 / z));
    return `left:${fx - ox * fw * z}px;top:${fy - oy * fh * z}px;width:${fw * z}px;height:${fh * z}px;${clip}`;
  });

  let raf = 0;
  function draw() {
    raf = requestAnimationFrame(draw);
    const v = video;
    if (!canvas || !v || v.readyState < 2 || direct) return;
    const dpr = window.devicePixelRatio || 1;
    const cw = Math.round(frame.w * dpr), ch = Math.round(frame.h * dpr);
    if (canvas.width !== cw || canvas.height !== ch) { canvas.width = cw; canvas.height = ch; }
    const ctx = canvas.getContext('2d')!;
    const t = ed.time;
    // Image source après zoom (rectangle visible de la source)
    const { z, cx, cy } = zoomAt(t);
    const zw = srcW / z, zh = srcH / z;
    const zx = Math.max(0, Math.min(srcW - zw, cx * srcW - zw / 2)), zy = Math.max(0, Math.min(srcH - zh, cy * srcH - zh / 2));
    const vx = v.videoWidth / srcW, vy = v.videoHeight / srcH;   // la vidéo peut être un aperçu d'une autre taille
    // Dessine la source (zoomée, floutée par zones) dans le rectangle (dx,dy,dw,dh) en n'en prenant que (sx..sw) relatif
    const drawSource = (sx: number, sy: number, sw: number, sh: number, dx: number, dy: number, dw: number, dh: number, filter = 'none') => {
      ctx.filter = filter;
      const rx = zx + sx * zw, ry = zy + sy * zh, rw = sw * zw, rh = sh * zh;
      ctx.drawImage(v, rx * vx, ry * vy, rw * vx, rh * vy, dx, dy, dw, dh);
      ctx.filter = 'none';
      if (filter !== 'none') return;
      // zones floutées actives (en coordonnées source, avant zoom)
      for (const b of ed.project.blurs) {
        if (t < b.start || t > b.end) continue;
        const bx = b.x * srcW, by = b.y * srcH, bW = b.w * srcW, bH = b.h * srcH;
        // intersection avec la région dessinée
        const ix = Math.max(bx, rx), iy = Math.max(by, ry), ix2 = Math.min(bx + bW, rx + rw), iy2 = Math.min(by + bH, ry + rh);
        if (ix2 <= ix || iy2 <= iy) continue;
        const ddx = dx + ((ix - rx) / rw) * dw, ddy = dy + ((iy - ry) / rh) * dh, ddw = ((ix2 - ix) / rw) * dw, ddh = ((iy2 - iy) / rh) * dh;
        ctx.save();
        ctx.beginPath(); ctx.rect(ddx, ddy, ddw, ddh); ctx.clip();
        ctx.filter = `blur(${Math.max(6, Math.min(ddw, ddh) / 7)}px)`;
        ctx.drawImage(v, (ix - 20) * vx, (iy - 20) * vy, (ix2 - ix + 40) * vx, (iy2 - iy + 40) * vy, ddx - (20 / rw) * dw, ddy - (20 / rh) * dh, ddw + (40 / rw) * dw, ddh + (40 / rh) * dh);
        ctx.restore();
      }
    };
    ctx.fillStyle = '#000';
    ctx.fillRect(0, 0, cw, ch);
    if (aspect === '16:9') {
      drawSource(0, 0, 1, 1, 0, 0, cw, ch);
    } else {
      const mode: CropMode = ed.project.vertical.mode;
      const srcAspect = srcW / srcH, oa = 9 / 16;
      if (mode === 'blurBackground' || mode === 'none') {
        // fond : image entière agrandie et floutée ; devant : image entière contenue
        const bgW = ch * srcAspect;
        drawSource(0, 0, 1, 1, (cw - bgW) / 2, 0, bgW, ch, 'blur(18px) brightness(0.86)');
        const fh = cw / srcAspect;
        drawSource(0, 0, 1, 1, 0, (ch - fh) / 2, cw, fh);
      } else if (mode === 'webcamTop') {
        const r = ed.project.vertical.webcamRect, share = Math.min(0.6, Math.max(0.2, ed.project.vertical.webcamShare));
        const topH = ch * share, botH = ch - topH;
        // webcam : remplit le haut (recadrée)
        const ra = (r.w * srcW) / (r.h * srcH), ta = cw / topH;
        let sw = r.w, sh = r.h, sx = r.x, sy = r.y;
        if (ra > ta) { sw = (r.h * srcH * ta) / srcW; sx = r.x + (r.w - sw) / 2; } else { sh = (r.w * srcW) / ta / srcH; sy = r.y + (r.h - sh) / 2; }
        drawSource(sx, sy, sw, sh, 0, 0, cw, topH);
        const ba = cw / botH, gw = Math.min(1, (ba * srcH) / srcW);
        drawSource((1 - gw) * (ed.project.vertical.position ?? 0.5), 0, gw, Math.min(1, (srcW * gw) / ba / srcH), 0, topH, cw, botH);
      } else {
        const gw = Math.min(1, (oa * srcH) / srcW);
        const x = posAt(t);
        drawSource((1 - gw) * x, 0, gw, 1, 0, 0, cw, ch);
      }
    }
    checkCanvas(ctx, cw, ch);
  }
  $effect(() => { raf = requestAnimationFrame(draw); return () => cancelAnimationFrame(raf); });

  // ── Superpositions ──
  const texts = $derived(ed.project.texts.map((t, i) => ({ t, i })).filter(({ t }) => ed.time >= t.start && ed.time <= t.end));
  const caption = $derived(ed.project.captions.find((c) => ed.time >= c.start && ed.time <= c.end));
  const minSide = $derived(Math.min(frame.w, frame.h));

  // Glisser un texte
  let drag: { kind: string; index: number; ox: number; oy: number; sx: number; sy: number } | null = null;
  function startDrag(e: PointerEvent, kind: string, index: number, x: number, y: number) {
    e.stopPropagation();
    (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    ed.selection = { kind: kind as any, index };
    drag = { kind, index, ox: x, oy: y, sx: e.clientX, sy: e.clientY };
  }
  function moveDrag(e: PointerEvent) {
    if (!drag) return;
    const dx = (e.clientX - drag.sx) / frame.w, dy = (e.clientY - drag.sy) / frame.h;
    const d = drag;
    if (d.kind === 'text') ed.change((p) => { p.texts[d.index].x = clamp(d.ox + dx); p.texts[d.index].y = clamp(d.oy + dy); }, `text-move-${d.index}`);
    if (d.kind === 'blur' && aspect === '16:9') ed.change((p) => { const b = p.blurs[d.index]; b.x = clamp(d.ox + dx, 0, 1 - b.w); b.y = clamp(d.oy + dy, 0, 1 - b.h); }, `blur-move-${d.index}`);
    if (d.kind === 'blur-size' && aspect === '16:9') ed.change((p) => { const b = p.blurs[d.index]; b.w = clamp(d.ox + dx, 0.03, 1 - b.x); b.h = clamp(d.oy + dy, 0.03, 1 - b.y); }, `blur-size-${d.index}`);
    if (d.kind === 'crop' || d.kind === 'vframe') {
      // Vue verticale : on tire l'image (sens inverse) ; vue paysage : on tire le cadre lui-même
      const v = d.kind === 'crop'
        ? clamp(d.ox - (e.clientX - d.sx) / (frame.w * 1.5))
        : clamp(d.ox + (e.clientX - d.sx) / Math.max(1, frame.w * (1 - gwFrac)));
      setFramePos(v, d.kind);
    }
  }
  const clamp = (v: number, a = 0, b = 1) => Math.max(a, Math.min(b, v));
  /** Cadre fixe : une seule position. Suivre l'action : une clé à l'instant courant. */
  function setFramePos(v: number, key: string) {
    if (ed.project.vertical.mode === 'manual') {
      const t = Math.round(ed.time * 100) / 100;
      ed.change((p) => {
        const k = p.vertical.cropX.find((x) => Math.abs(x.time - t) < 0.05);
        if (k) k.value = v; else p.vertical.cropX.push({ time: t, value: v });
        p.vertical.cropX.sort((a, b) => a.time - b.time);
      }, 'crop-drag');
    } else ed.change((p) => (p.vertical.position = v), 'frame-pos');
  }
  function stageDown(e: PointerEvent) {
    if (aspect === '9:16' && framing && ed.tab === 'vertical') {
      (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
      drag = { kind: 'crop', index: 0, ox: posAt(ed.time), oy: 0, sx: e.clientX, sy: 0 };
      return;
    }
    if (showFrame) {
      // Clic dans l'image : le cadre se centre sur le clic, puis suit la souris
      const fx = (e.clientX - (e.currentTarget as HTMLElement).getBoundingClientRect().left) / frame.w;
      const v = clamp((fx - gwFrac / 2) / Math.max(0.0001, 1 - gwFrac));
      setFramePos(v, 'vframe');
      (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
      drag = { kind: 'vframe', index: 0, ox: v, oy: 0, sx: e.clientX, sy: 0 };
      return;
    }
    // Clic sur l'image avec un zoom sélectionné : centre le zoom à cet endroit
    if (ed.selection?.kind === 'zoom' && aspect === '16:9') {
      const r = (e.currentTarget as HTMLElement).getBoundingClientRect();
      const i = ed.selection.index;
      ed.change((p) => { p.zooms[i].centerX = clamp((e.clientX - r.left) / r.width); p.zooms[i].centerY = clamp((e.clientY - r.top) / r.height); });
      return;
    }
    ed.selection = null;
  }
  const textStyle = (t: { size: number; color: string; style: string }) => {
    const px = Math.max(6, t.size * minSide);
    const base = `font-size:${px}px;color:${t.color};line-height:1.2;`;
    if (t.style === 'boite') return base + `background:rgba(0,0,0,.62);padding:${px / 3}px ${px / 3}px;`;
    if (t.style === 'simple') return base + 'text-shadow:2px 2px 0 rgba(0,0,0,.5);';
    const w = Math.max(1, px / 12);
    return base + `-webkit-text-stroke:${w * 2}px #000;paint-order:stroke fill;`;
  };
</script>

<div class="stage" bind:this={box} bind:clientWidth={bw} bind:clientHeight={bh}>
  <video bind:this={video} src={ed.media.url ?? undefined} preload="auto" playsinline class="src" class:direct style={directStyle}></video>
  <div class="frame" style:left="{frame.x}px" style:top="{frame.y}px" style:width="{frame.w}px" style:height="{frame.h}px"
    onpointerdown={stageDown} onpointermove={moveDrag} onpointerup={() => (drag = null)} role="presentation"
    class:crosshair={ed.selection?.kind === 'zoom'} class:grab={(aspect === '9:16' && framing && ed.tab === 'vertical') || showFrame} class:clip={showFrame}>
    <canvas bind:this={canvas} class:hidden={direct}></canvas>
    {#if showFrame}
      <div class="vframe" style:left="{(1 - gwFrac) * posAt(ed.time) * 100}%" style:width="{gwFrac * 100}%"><span class="vlabel">9:16</span></div>
    {/if}

    {#if aspect === '16:9'}
      {#each ed.project.blurs as b, i}
        {#if ed.time >= b.start && ed.time <= b.end || (ed.selection?.kind === 'blur' && ed.selection.index === i)}
          <div class="blurbox" class:sel={ed.selection?.kind === 'blur' && ed.selection.index === i}
            style:left="{b.x * 100}%" style:top="{b.y * 100}%" style:width="{b.w * 100}%" style:height="{b.h * 100}%"
            onpointerdown={(e) => startDrag(e, 'blur', i, b.x, b.y)} onpointermove={moveDrag} onpointerup={() => (drag = null)} role="presentation">
            <span class="handle" onpointerdown={(e) => startDrag(e, 'blur-size', i, b.w, b.h)} onpointermove={moveDrag} onpointerup={() => (drag = null)} role="presentation"></span>
          </div>
        {/if}
      {/each}
      {#if ed.selection?.kind === 'zoom'}
        {@const zk = ed.project.zooms[ed.selection.index]}
        {#if zk}<div class="zoomframe" style:left="{(zk.centerX - 0.5 / zk.zoom) * 100}%" style:top="{(zk.centerY - 0.5 / zk.zoom) * 100}%" style:width="{100 / zk.zoom}%" style:height="{100 / zk.zoom}%"></div>{/if}
      {/if}
    {/if}

    {#each texts as { t, i } (i)}
      <div class="text" class:sel={ed.selection?.kind === 'text' && ed.selection.index === i} style="left:{t.x * 100}%;top:{t.y * 100}%;{textStyle(t)}"
        onpointerdown={(e) => startDrag(e, 'text', i, t.x, t.y)} onpointermove={moveDrag} onpointerup={() => (drag = null)} role="presentation">{t.text}</div>
    {/each}

    {#if caption}
      {@const cs = ed.project.captionStyle}
      {@const words = caption.words.length ? caption.words : [{ start: caption.start, end: caption.end, text: caption.text }]}
      <div class="caption" style="top:{cs.y * 100}%;font-size:{cs.size * minSide}px;-webkit-text-stroke:{(cs.size * minSide) / 4.5}px #000;">
        {#each words as w, wi}
          {@const on = cs.wordByWord && caption.words.length > 1 && ed.time >= w.start && (wi === words.length - 1 || ed.time < words[wi + 1].start)}
          <span style:color={on ? cs.highlight : cs.color}>{cs.uppercase ? w.text.toUpperCase() : w.text}</span>{' '}
        {/each}
      </div>
    {/if}
  </div>

  <div class="aspect">
    <Segmented bind:value={aspect} size="sm" label="Format de l'aperçu" options={[{ value: '16:9', label: 'Paysage' }, { value: '9:16', label: 'Vertical' }]} />
  </div>
  {#if showFrame && ed.project.vertical.mode === 'center'}
    <p class="hint">Glissez le cadre sur la partie intéressante : c'est ce qui sera gardé en vertical.</p>
  {:else if showFrame}
    <p class="hint">Glissez le cadre pour suivre l'action : une clé est posée à l'instant courant.</p>
  {:else if aspect === '9:16' && framing && ed.tab === 'vertical'}
    <p class="hint">Glissez l'image vers la gauche ou la droite pour choisir ce qui est gardé.</p>
  {:else if ed.selection?.kind === 'zoom' && aspect === '16:9'}
    <p class="hint">Cliquez sur l'image pour centrer le zoom.</p>
  {/if}
</div>

<style>
  .stage { position: relative; flex: 1; min-height: 0; background: var(--stage); overflow: hidden; }
  .src { position: absolute; width: 2px; height: 2px; opacity: 0; pointer-events: none; }
  .src.direct { opacity: 1; object-fit: fill; }
  canvas.hidden { visibility: hidden; }
  .frame { position: absolute; user-select: none; }
  .frame.clip { overflow: hidden; }
  .frame.crosshair { cursor: crosshair; }
  canvas { width: 100%; height: 100%; display: block; }
  .blurbox { position: absolute; border: 1px dashed rgba(255, 255, 255, 0.55); cursor: move; }
  .blurbox.sel { border: 1px solid var(--accent); }
  .handle { position: absolute; right: -5px; bottom: -5px; width: 10px; height: 10px; background: var(--accent); border-radius: 2px; cursor: nwse-resize; }
  .grab { cursor: grab; }
  .grab:active { cursor: grabbing; }
  .vframe { position: absolute; top: 0; bottom: 0; border: 2px solid var(--accent); box-shadow: 0 0 0 9999px rgba(0, 0, 0, 0.55); pointer-events: none; border-radius: 2px; }
  .vlabel { position: absolute; top: 6px; left: 6px; padding: 1px 6px; border-radius: var(--r-sm); background: var(--accent); color: var(--accent-ink); font-size: 11px; font-weight: 700; }
  .zoomframe { position: absolute; border: 1px solid var(--accent); box-shadow: 0 0 0 9999px rgba(0, 0, 0, 0.35); pointer-events: none; }
  .text { position: absolute; transform: translate(-50%, -50%); font-family: 'Geist', sans-serif; font-weight: 700; text-align: center; white-space: pre-wrap; max-width: 90%; width: max-content; cursor: move; border-radius: 2px; }
  .text.sel { outline: 1px solid var(--accent); outline-offset: 4px; }
  .caption { position: absolute; left: 5%; right: 5%; transform: translateY(-50%); text-align: center; font-family: 'Geist', sans-serif; font-weight: 800; line-height: 1.15; paint-order: stroke fill; pointer-events: none; }
  .aspect { position: absolute; top: 12px; right: 12px; }
  .hint { position: absolute; left: 50%; bottom: 10px; transform: translateX(-50%); font-size: 12px; color: var(--text-2); background: rgba(8, 9, 11, 0.8); padding: 4px 10px; border-radius: var(--r); }
</style>
