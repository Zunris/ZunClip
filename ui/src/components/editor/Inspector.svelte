<script lang="ts">
  import type { EditorState } from '../../lib/editor.svelte';
  import { segDuration } from '../../lib/editor.svelte';
  import { call } from '../../lib/bridge';
  import { app } from '../../lib/app.svelte';
  import { timecode, db } from '../../lib/format';
  import Slider from '../ui/Slider.svelte';
  import Segmented from '../ui/Segmented.svelte';
  import Select from '../ui/Select.svelte';
  import Button from '../ui/Button.svelte';
  import Toggle from '../ui/Toggle.svelte';
  import { Plus, Trash2, Music, X, Type, Droplets, ZoomIn, Captions } from '@lucide/svelte';

  let { ed }: { ed: EditorState } = $props();
  const p = $derived(ed.project);
  const tabs = [
    { value: 'audio', label: 'Audio' }, { value: 'texte', label: 'Texte' }, { value: 'effets', label: 'Effets' },
    { value: 'vertical', label: 'Vertical' }, { value: 'sous-titres', label: 'Sous-titres' },
  ];
  const colors = ['#FFFFFF', '#FFE14D', '#3DDC97', '#4DA3FF', '#FF5C5C', '#111317'];
  const seg = $derived(ed.selection?.kind === 'segment' ? p.segments[ed.selection.index] : null);
  const volDb = (v: number) => (v <= 0.001 ? -60 : 20 * Math.log10(v));
  const fromDb = (d: number) => (d <= -59.5 ? 0 : Math.pow(10, d / 20));

  function addText() {
    const t = ed.time;
    ed.change((pr) => pr.texts.push({ text: 'Votre texte', start: t, end: Math.min(ed.duration, t + 3), x: 0.5, y: 0.15, size: 0.07, color: '#FFFFFF', style: 'contour' }));
    ed.selection = { kind: 'text', index: p.texts.length - 1 };
  }
  function addBlur() {
    const t = ed.time;
    ed.change((pr) => pr.blurs.push({ x: 0.4, y: 0.4, w: 0.2, h: 0.12, start: Math.max(0, t - 0.01), end: Math.min(ed.duration, t + 3) }));
    ed.selection = { kind: 'blur', index: p.blurs.length - 1 };
  }
  function addZoom() {
    const t = Math.round(ed.time * 100) / 100;
    ed.change((pr) => {
      if (!pr.zooms.length && t > 0.3) pr.zooms.push({ time: Math.max(0, t - 0.6), zoom: 1, centerX: 0.5, centerY: 0.5 });
      pr.zooms.push({ time: t, zoom: 1.6, centerX: 0.5, centerY: 0.5 });
      pr.zooms.sort((a, b) => a.time - b.time);
    });
    ed.selection = { kind: 'zoom', index: p.zooms.findIndex((z) => Math.abs(z.time - t) < 0.001) };
  }
  async function addMusic() {
    const f = await call<string | null>('projet.musique');
    if (f) ed.change((pr) => (pr.music = { path: f, start: 0, offset: 0, volume: 0.35, fadeIn: 1, fadeOut: 2 }));
  }
  function addCaption() {
    const t = ed.time;
    ed.change((pr) => { pr.captions.push({ start: t, end: Math.min(ed.duration, t + 2), text: 'Sous-titre', words: [] }); pr.captions.sort((a, b) => a.start - b.start); });
    ed.selection = { kind: 'caption', index: p.captions.findIndex((c) => c.start === t) };
  }
  const selText = $derived(ed.selection?.kind === 'text' ? p.texts[ed.selection.index] : null);
  const selBlur = $derived(ed.selection?.kind === 'blur' ? p.blurs[ed.selection.index] : null);
  const selZoom = $derived(ed.selection?.kind === 'zoom' ? p.zooms[ed.selection.index] : null);
  const selCap = $derived(ed.selection?.kind === 'caption' ? p.captions[ed.selection.index] : null);
  const idx = $derived(ed.selection?.index ?? -1);
  $effect(() => {
    const k = ed.selection?.kind;
    if (k === 'text') ed.tab = 'texte';
    else if (k === 'blur' || k === 'zoom') ed.tab = 'effets';
    else if (k === 'caption') ed.tab = 'sous-titres';
  });
</script>

<aside class="insp">
  {#if seg}
    {@const i = ed.selection!.index}
    <section class="seg">
      <div class="head"><h3>Morceau {i + 1}</h3><span class="num faint">{timecode(seg.in)} → {timecode(seg.out)}</span></div>
      <div class="field">
        <span>Vitesse</span>
        <Segmented value={seg.speedEnd == null ? seg.speed : 'rampe'} size="sm" label="Vitesse"
          onchange={(v) => ed.change((pr) => { const s = pr.segments[i]; if (v === 'rampe') { s.speedEnd = s.speed === 1 ? 0.25 : 1; } else { s.speed = Number(v); s.speedEnd = null; } })}
          options={[{ value: 0.25, label: '¼×' }, { value: 0.5, label: '½×' }, { value: 1, label: '1×' }, { value: 2, label: '2×' }, { value: 4, label: '4×' }, { value: 'rampe', label: 'Rampe' }]} />
      </div>
      {#if seg.speedEnd != null}
        <div class="field"><span>Vitesse au début</span><Slider value={seg.speed} min={0.1} max={4} step={0.05} width="100%" format={(v) => `${v.toFixed(2).replace('.', ',')}×`} label="Vitesse au début" oninput={(v) => ed.change((pr) => (pr.segments[i].speed = v), 'ramp-a')} /></div>
        <div class="field"><span>Vitesse à la fin</span><Slider value={seg.speedEnd} min={0.1} max={4} step={0.05} width="100%" format={(v) => `${v.toFixed(2).replace('.', ',')}×`} label="Vitesse à la fin" oninput={(v) => ed.change((pr) => (pr.segments[i].speedEnd = v), 'ramp-b')} /></div>
      {/if}
      <p class="faint small">Durée dans le montage : <span class="num">{timecode(segDuration(seg))}</span>. Glissez les bords du morceau dans la ligne de temps pour le raccourcir.</p>
      <div class="row-actions">
        <Button size="sm" variant="ghost" disabled={i === 0} onclick={() => ed.change((pr) => { const [s] = pr.segments.splice(i, 1); pr.segments.splice(i - 1, 0, s); ed.selection = { kind: 'segment', index: i - 1 }; })}>Avancer</Button>
        <Button size="sm" variant="ghost" disabled={i === p.segments.length - 1} onclick={() => ed.change((pr) => { const [s] = pr.segments.splice(i, 1); pr.segments.splice(i + 1, 0, s); ed.selection = { kind: 'segment', index: i + 1 }; })}>Reculer</Button>
        <Button size="sm" variant="ghost" icon={Trash2} disabled={p.segments.length < 2} onclick={() => ed.removeSegment(i)}>Supprimer</Button>
      </div>
    </section>
  {/if}

  <div class="tabs"><Segmented bind:value={ed.tab} size="sm" label="Panneaux" options={tabs} /></div>

  <div class="panel">
    {#if ed.tab === 'audio'}
      <p class="lead">Chaque source a sa piste : activez, coupez ou réglez-les séparément. L'aperçu et l'export appliquent les mêmes réglages.</p>
      {#each p.tracks as t (t.index)}
        <div class="track" class:off={!t.enabled}>
          <div class="tr-head">
            <Toggle checked={t.enabled} label="Activer {t.name}" onchange={(v) => ed.change((pr) => (pr.tracks.find((x) => x.index === t.index)!.enabled = v))} />
            <span class="tn">{t.name}</span>
          </div>
          <Slider value={volDb(t.volume)} min={-40} max={12} step={0.5} width="100%" label="Volume de {t.name}" format={(v) => (v <= -39.9 ? '−∞' : `${db(v)} dB`)}
            oninput={(v) => ed.change((pr) => (pr.tracks.find((x) => x.index === t.index)!.volume = fromDb(v <= -39.9 ? -60 : v)), `vol-${t.index}`)} />
          {#if t.curve.length}
            <div class="curve"><span class="faint small">{t.curve.length} point{t.curve.length > 1 ? 's' : ''} de volume</span><button class="link" onclick={() => ed.change((pr) => (pr.tracks.find((x) => x.index === t.index)!.curve = []))}>Effacer</button></div>
          {/if}
          <button class="link small" onclick={() => ed.change((pr) => { const tr = pr.tracks.find((x) => x.index === t.index)!; const time = Math.round(ed.time * 100) / 100; tr.curve = [...tr.curve.filter((k) => Math.abs(k.time - time) > 0.05), { time, value: 1 }].sort((a, b) => a.time - b.time); })}>
            Point de volume à {timecode(ed.time)}
          </button>
          {#if t.curve.length}
            {#each t.curve as k, ki}
              <div class="kp"><span class="num faint">{timecode(k.time)}</span>
                <Slider value={volDb(k.value)} min={-40} max={12} step={0.5} width="100%" label="Volume" format={(v) => `${db(v)} dB`}
                  oninput={(v) => ed.change((pr) => (pr.tracks.find((x) => x.index === t.index)!.curve[ki].value = fromDb(v)), `kp-${t.index}-${ki}`)} />
                <button class="x" aria-label="Retirer" onclick={() => ed.change((pr) => pr.tracks.find((x) => x.index === t.index)!.curve.splice(ki, 1))}><X size={12} /></button>
              </div>
            {/each}
          {/if}
        </div>
      {/each}
      <div class="group">
        <h4>Fondus du son</h4>
        <div class="field"><span>Entrée</span><Slider value={p.audioFadeIn} min={0} max={5} step={0.1} width="100%" format={(v) => `${v.toFixed(1).replace('.', ',')} s`} label="Fondu d'entrée" oninput={(v) => ed.change((pr) => (pr.audioFadeIn = v), 'afi')} /></div>
        <div class="field"><span>Sortie</span><Slider value={p.audioFadeOut} min={0} max={5} step={0.1} width="100%" format={(v) => `${v.toFixed(1).replace('.', ',')} s`} label="Fondu de sortie" oninput={(v) => ed.change((pr) => (pr.audioFadeOut = v), 'afo')} /></div>
      </div>
      <div class="group">
        <h4>Musique</h4>
        {#if p.music}
          <div class="music"><Music size={14} /><span class="mn" title={p.music.path}>{p.music.path.split(/[\\/]/).pop()}</span><button class="x" aria-label="Retirer la musique" onclick={() => ed.change((pr) => (pr.music = null))}><X size={12} /></button></div>
          <div class="field"><span>Volume</span><Slider value={p.music.volume} min={0} max={1.5} step={0.01} width="100%" format={(v) => `${Math.round(v * 100)} %`} label="Volume de la musique" oninput={(v) => ed.change((pr) => (pr.music!.volume = v), 'mv')} /></div>
          <div class="field"><span>Début dans le montage</span><Slider value={p.music.start} min={0} max={Math.max(1, ed.duration)} step={0.1} width="100%" format={(v) => timecode(v)} label="Début" oninput={(v) => ed.change((pr) => (pr.music!.start = v), 'ms')} /></div>
          <div class="field"><span>Commencer la musique à</span><Slider value={p.music.offset} min={0} max={300} step={0.5} width="100%" format={(v) => timecode(v)} label="Décalage" oninput={(v) => ed.change((pr) => (pr.music!.offset = v), 'mo')} /></div>
        {:else}
          <Button size="sm" icon={Plus} onclick={addMusic}>Ajouter une musique</Button>
        {/if}
      </div>

    {:else if ed.tab === 'texte'}
      <Button size="sm" icon={Type} onclick={addText}>Ajouter un texte à {timecode(ed.time)}</Button>
      {#if selText}
        <div class="group">
          <textarea rows="2" value={selText.text} aria-label="Texte" oninput={(e) => ed.change((pr) => (pr.texts[idx].text = (e.target as HTMLTextAreaElement).value), `txt-${idx}`)}></textarea>
          <div class="field"><span>Style</span>
            <Segmented value={selText.style} size="sm" label="Style" onchange={(v) => ed.change((pr) => (pr.texts[idx].style = v))} options={[{ value: 'contour', label: 'Contour' }, { value: 'boite', label: 'Bandeau' }, { value: 'simple', label: 'Ombre' }]} />
          </div>
          <div class="field"><span>Couleur</span>
            <div class="swatches">{#each colors as c}<button class="sw" class:on={selText.color.toUpperCase() === c} style:background={c} aria-label="Couleur {c}" onclick={() => ed.change((pr) => (pr.texts[idx].color = c))}></button>{/each}</div>
          </div>
          <div class="field"><span>Taille</span><Slider value={selText.size} min={0.03} max={0.2} step={0.005} width="100%" label="Taille" format={(v) => `${Math.round(v * 1000) / 10} %`} oninput={(v) => ed.change((pr) => (pr.texts[idx].size = v), `ts-${idx}`)} /></div>
          <p class="faint small">Glissez le texte sur l'image pour le placer. Durée : <span class="num">{timecode(selText.start)} → {timecode(selText.end)}</span></p>
          <Button size="sm" variant="ghost" icon={Trash2} onclick={() => { ed.change((pr) => pr.texts.splice(idx, 1)); ed.selection = null; }}>Supprimer le texte</Button>
        </div>
      {:else if p.texts.length}
        <p class="faint small">Sélectionnez un texte dans la ligne de temps ou sur l'image pour le modifier.</p>
      {/if}

    {:else if ed.tab === 'effets'}
      <div class="adds">
        <Button size="sm" icon={Droplets} onclick={addBlur}>Zone floutée</Button>
        <Button size="sm" icon={ZoomIn} onclick={addZoom}>Zoom à {timecode(ed.time)}</Button>
      </div>
      {#if selBlur}
        <div class="group">
          <h4>Zone floutée</h4>
          <p class="faint small">Déplacez et redimensionnez la zone directement sur l'image. Pour cacher un pseudo, un chat, une adresse.</p>
          <Button size="sm" variant="ghost" icon={Trash2} onclick={() => { ed.change((pr) => pr.blurs.splice(idx, 1)); ed.selection = null; }}>Supprimer la zone</Button>
        </div>
      {:else if selZoom}
        <div class="group">
          <h4>Zoom à <span class="num">{timecode(selZoom.time)}</span></h4>
          <div class="field"><span>Grossissement</span><Slider value={selZoom.zoom} min={1} max={4} step={0.05} width="100%" format={(v) => `${v.toFixed(2).replace('.', ',')}×`} label="Grossissement" oninput={(v) => ed.change((pr) => (pr.zooms[idx].zoom = v), `z-${idx}`)} /></div>
          <p class="faint small">Cliquez sur l'image pour choisir le centre. Entre deux zooms, la caméra glisse en douceur. Ajoutez un zoom à 1× pour revenir au plan large.</p>
          <Button size="sm" variant="ghost" icon={Trash2} onclick={() => { ed.change((pr) => pr.zooms.splice(idx, 1)); ed.selection = null; }}>Supprimer ce zoom</Button>
        </div>
      {/if}
      <div class="group">
        <h4>Fondus de l'image</h4>
        <div class="field"><span>Ouverture au noir</span><Slider value={p.videoFadeIn} min={0} max={3} step={0.1} width="100%" format={(v) => `${v.toFixed(1).replace('.', ',')} s`} label="Fondu d'entrée" oninput={(v) => ed.change((pr) => (pr.videoFadeIn = v), 'vfi')} /></div>
        <div class="field"><span>Fermeture au noir</span><Slider value={p.videoFadeOut} min={0} max={3} step={0.1} width="100%" format={(v) => `${v.toFixed(1).replace('.', ',')} s`} label="Fondu de sortie" oninput={(v) => ed.change((pr) => (pr.videoFadeOut = v), 'vfo')} /></div>
      </div>

    {:else if ed.tab === 'vertical'}
      <p class="lead">Pour TikTok, Shorts et Reels (9:16). L'aperçu montre le résultat.</p>
      <div class="modes">
        {#each [{ v: 'center', l: 'Cadre fixe', d: 'Vous placez le cadre où vous voulez.' }, { v: 'manual', l: 'Suivre l\'action', d: 'Vous déplacez le cadre au fil du clip.' }, { v: 'blurBackground', l: 'Fond flouté', d: 'Image entière, fond flou derrière.' }, { v: 'webcamTop', l: 'Webcam en haut', d: 'Une zone (webcam) en haut, le jeu en bas.' }] as m}
          <button class="mode" class:on={p.vertical.mode === m.v} onclick={() => ed.change((pr) => (pr.vertical.mode = m.v as any))}>
            <span class="ml">{m.l}</span><span class="md faint">{m.d}</span>
          </button>
        {/each}
      </div>
      {#if p.vertical.mode === 'center' || p.vertical.mode === 'webcamTop'}
        {@const pos = p.vertical.position ?? 0.5}
        <div class="field"><span>{p.vertical.mode === 'webcamTop' ? 'Position du jeu' : 'Position du cadre'}</span>
          <div class="posbtns">
            {#each [{ v: 0, l: 'Gauche' }, { v: 0.5, l: 'Centre' }, { v: 1, l: 'Droite' }] as b}
              <button class:on={Math.abs(pos - b.v) < 0.01} onclick={() => ed.change((pr) => (pr.vertical.position = b.v))}>{b.l}</button>
            {/each}
          </div>
          <Slider value={pos} min={0} max={1} step={0.005} width="100%" label="Position du cadre"
            format={(v) => (v < 0.02 ? 'Gauche' : v > 0.98 ? 'Droite' : Math.abs(v - 0.5) < 0.02 ? 'Centre' : `${Math.round(v * 100)} %`)}
            oninput={(v) => ed.change((pr) => (pr.vertical.position = v), 'frame-pos')} />
        </div>
        {#if p.vertical.mode === 'center'}<p class="faint small">Ou glissez le cadre vert directement sur l'image.</p>{/if}
      {/if}
      {#if p.vertical.mode === 'manual'}
        <p class="faint small">Glissez l'image dans l'aperçu à différents moments : chaque position devient une clé, le cadre glisse en douceur entre elles. {p.vertical.cropX.length} clé{p.vertical.cropX.length > 1 ? 's' : ''}.</p>
        {#if p.vertical.cropX.length}<Button size="sm" variant="ghost" onclick={() => ed.change((pr) => (pr.vertical.cropX = []))}>Effacer les clés</Button>{/if}
      {:else if p.vertical.mode === 'webcamTop'}
        <div class="group">
          <h4>Zone de la webcam dans l'image</h4>
          {#each [['x', 'Gauche'], ['y', 'Haut'], ['w', 'Largeur'], ['h', 'Hauteur']] as [k, l]}
            <div class="field"><span>{l}</span><Slider value={(p.vertical.webcamRect as any)[k]} min={0} max={1} step={0.005} width="100%" format={(v) => `${Math.round(v * 100)} %`} label={l}
              oninput={(v) => ed.change((pr) => ((pr.vertical.webcamRect as any)[k] = v), `wr-${k}`)} /></div>
          {/each}
          <div class="field"><span>Hauteur occupée par la webcam</span><Slider value={p.vertical.webcamShare} min={0.2} max={0.6} step={0.01} width="100%" format={(v) => `${Math.round(v * 100)} %`} label="Part de la webcam" oninput={(v) => ed.change((pr) => (pr.vertical.webcamShare = v), 'ws')} /></div>
        </div>
      {/if}

    {:else}
      <p class="lead">Sous-titres en gros caractères, mot par mot, façon TikTok.</p>
      <div class="adds"><Button size="sm" icon={Captions} onclick={addCaption}>Ajouter à {timecode(ed.time)}</Button></div>
      <p class="faint small whisper">La transcription automatique (Whisper, sur ce PC) demande un modèle à télécharger une fois. Elle n'est pas encore incluse dans cette version : les sous-titres se saisissent à la main.</p>
      {#if selCap}
        <div class="group">
          <textarea rows="2" value={selCap.text} aria-label="Sous-titre" oninput={(e) => ed.change((pr) => { pr.captions[idx].text = (e.target as HTMLTextAreaElement).value; pr.captions[idx].words = []; }, `cap-${idx}`)}></textarea>
          <Button size="sm" variant="ghost" icon={Trash2} onclick={() => { ed.change((pr) => pr.captions.splice(idx, 1)); ed.selection = null; }}>Supprimer</Button>
        </div>
      {/if}
      {#if p.captions.length}
        <div class="group">
          <h4>Style</h4>
          <div class="field"><span>Mot en couleur</span>
            <div class="swatches">{#each colors.slice(0, 5) as c}<button class="sw" class:on={p.captionStyle.highlight.toUpperCase() === c} style:background={c} aria-label="Couleur {c}" onclick={() => ed.change((pr) => (pr.captionStyle.highlight = c))}></button>{/each}</div>
          </div>
          <div class="field"><span>Position</span><Slider value={p.captionStyle.y} min={0.1} max={0.9} step={0.01} width="100%" format={(v) => `${Math.round(v * 100)} %`} label="Position" oninput={(v) => ed.change((pr) => (pr.captionStyle.y = v), 'cy')} /></div>
          <div class="field"><span>Taille</span><Slider value={p.captionStyle.size} min={0.03} max={0.12} step={0.005} width="100%" format={(v) => `${Math.round(v * 1000) / 10} %`} label="Taille" oninput={(v) => ed.change((pr) => (pr.captionStyle.size = v), 'cs')} /></div>
          <div class="inline"><span>Majuscules</span><Toggle checked={p.captionStyle.uppercase} label="Majuscules" onchange={(v) => ed.change((pr) => (pr.captionStyle.uppercase = v))} /></div>
        </div>
      {/if}
    {/if}
  </div>
</aside>

<style>
  .insp { border-left: 1px solid var(--line); background: var(--surface); display: flex; flex-direction: column; min-height: 0; overflow: auto; }
  .seg { padding: 14px 16px; border-bottom: 1px solid var(--line); display: flex; flex-direction: column; gap: 10px; background: var(--raised); }
  .head { display: flex; justify-content: space-between; align-items: baseline; }
  .head .num { font-size: 11px; }
  .tabs { padding: 12px 12px 0; }
  .tabs :global(.seg) { display: flex; }
  .tabs :global(button) { flex: 1; padding: 0 2px; font-size: 12px; white-space: nowrap; }
  .panel { padding: 14px 16px 24px; display: flex; flex-direction: column; gap: 14px; }
  .lead { color: var(--text-2); font-size: 12px; line-height: 1.55; }
  .small { font-size: 12px; line-height: 1.55; }
  .field { display: flex; flex-direction: column; gap: 6px; }
  .field > span:first-child { font-size: 12px; color: var(--text-2); }
  .inline { display: flex; justify-content: space-between; align-items: center; font-size: 12px; color: var(--text-2); }
  .group { display: flex; flex-direction: column; gap: 10px; padding-top: 14px; border-top: 1px solid var(--line); }
  h4 { margin: 0; font-size: 12px; font-weight: 600; }
  .track { display: flex; flex-direction: column; gap: 8px; padding: 10px 0; border-top: 1px solid var(--line); }
  .track.off .tn { opacity: 0.5; }
  .tr-head { display: flex; align-items: center; gap: 10px; }
  .tn { font-weight: 500; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .link { color: var(--text-2); text-align: left; }
  .link:hover { color: var(--text); }
  .curve { display: flex; justify-content: space-between; }
  .kp { display: grid; grid-template-columns: 52px 1fr 20px; align-items: center; gap: 6px; font-size: 11px; }
  .x { width: 20px; height: 20px; display: grid; place-items: center; border-radius: var(--r-sm); color: var(--text-3); }
  .x:hover { color: var(--text); background: var(--hover); }
  .music { display: flex; align-items: center; gap: 8px; padding: 8px 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); }
  .mn { flex: 1; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-size: 12px; }
  textarea { width: 100%; resize: vertical; padding: 8px 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; line-height: 1.5; }
  textarea:focus { border-color: var(--line-strong); }
  .swatches { display: flex; gap: 6px; }
  .sw { width: 22px; height: 22px; border-radius: var(--r-sm); box-shadow: inset 0 0 0 1px rgba(255, 255, 255, 0.18); }
  .sw.on { outline: 2px solid var(--accent); outline-offset: 2px; }
  .adds { display: flex; gap: 8px; flex-wrap: wrap; }
  .row-actions { display: flex; gap: 2px; margin-left: -8px; }
  .modes { display: flex; flex-direction: column; gap: 6px; }
  .mode { display: flex; flex-direction: column; gap: 2px; text-align: left; padding: 10px 12px; border-radius: var(--r); border: 1px solid var(--line); background: var(--bg); transition: border-color var(--t-fast) var(--ease); }
  .mode:hover { border-color: var(--line-strong); }
  .mode.on { border-color: var(--accent); }
  .ml { font-weight: 500; }
  .md { font-size: 12px; }
  .whisper { padding: 10px 12px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); }
  .posbtns { display: grid; grid-template-columns: repeat(3, 1fr); gap: 6px; margin-bottom: 6px; }
  .posbtns button { height: 30px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); font-size: 12px; font-weight: 500; color: var(--text-2); }
  .posbtns button:hover { border-color: var(--line-strong); color: var(--text); }
  .posbtns button.on { border-color: var(--accent); color: var(--text); background: color-mix(in srgb, var(--accent) 12%, transparent); }
</style>
