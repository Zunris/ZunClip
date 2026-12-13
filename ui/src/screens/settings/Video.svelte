<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import Row from '../../components/ui/Row.svelte';
  import Select from '../../components/ui/Select.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Slider from '../../components/ui/Slider.svelte';
  import { bytes } from '../../lib/format';
  import { outputSize, videoKbps, bytesPerSecond } from '../../lib/estimate';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  const encoders = $derived(app.state!.encoders);
  const codecKey = (x: string) => x.toLowerCase().replace('h264', 'h264');
  const available = (codec: string) => encoders.some((e) => codecKey(e.codec) === codec);
  const hwFor = (codec: string) => encoders.some((e) => codecKey(e.codec) === codec && e.hw);
  const forCodec = $derived(encoders.filter((e) => codecKey(e.codec) === c.video.codec));
  const chosen = $derived(c.video.encoder === 'auto' ? forCodec.find((e) => e.hw) ?? forCodec[0] : encoders.find((e) => e.name === c.video.encoder));

  // Cartes de préréglage : débit réel calculé pour la résolution et les images par seconde actuelles
  const size = $derived(outputSize(app.state!, c));
  const codecName = $derived(c.video.codec === 'h264' ? 'H.264' : c.video.codec === 'hevc' ? 'HEVC' : 'AV1');
  const mbps = (preset: 'light' | 'balanced' | 'max') => Math.round(videoKbps(c, size.w, size.h, preset) / 1100);
  const cards = $derived([
    { id: 'light', name: 'Performance max', detail: `${codecName} ${size.h}p${c.video.fps}, ${mbps('light')} Mb/s. Impact minimal en jeu.` },
    { id: 'balanced', name: 'Équilibré', detail: `${codecName} ${size.h}p${c.video.fps}, ${mbps('balanced')} Mb/s. Net en jeu, taille raisonnable.` },
    { id: 'max', name: 'Haute qualité', detail: `${codecName} ${size.h}p${c.video.fps}, ${mbps('max')} Mb/s. Pour le montage.` },
    { id: 'custom', name: 'Personnalisé', detail: 'Vos réglages ci-dessous.' },
  ]);
  const activeCard = $derived(c.video.preset === 'lossless' ? 'custom' : c.video.preset);
  function pickCard(id: string) { c.video.preset = id as any; save(); }
  const perMinute = $derived(bytesPerSecond(app.state!, c) * 60);
  // Personnalisé : « Sans perte » est un mode de débit de plus
  const rcValue = $derived(c.video.preset === 'lossless' ? 'lossless' : c.video.rateControl);
  function setRc(v: string) { if (v === 'lossless') c.video.preset = 'lossless'; else { c.video.preset = 'custom'; c.video.rateControl = v as any; } save(); }

  const presetHint: Record<string, string> = {
    light: 'Fichiers petits, idéal pour Discord. Qualité correcte en mouvement rapide.',
    balanced: 'Le bon compromis : net en jeu, taille raisonnable.',
    max: 'Très haute qualité pour le montage. Fichiers environ deux fois plus lourds.',
    lossless: 'Aucune perte. Fichiers énormes, réservé aux courtes captures.',
    custom: 'Réglez vous-même le mode et le débit.',
  };
</script>

<h3 class="sub first">Préréglage</h3>
<div class="cards" role="radiogroup" aria-label="Préréglage de qualité">
  {#each cards as card}
    <button class="card" class:on={activeCard === card.id} role="radio" aria-checked={activeCard === card.id} onclick={() => pickCard(card.id)}>
      <strong>{card.name}</strong>
      <span>{card.detail}</span>
    </button>
  {/each}
</div>

<h3 class="sub">Vidéo</h3>
<Row label="Codec" hint={c.video.codec === 'h264' ? 'Lisible partout (Discord, téléphones, montage).' : c.video.codec === 'hevc' ? '30 à 40 % plus léger à qualité égale. Moins bien pris en charge par certains sites.' : 'Le plus efficace. Demande une carte récente pour la lecture et l\'encodage.'}>
  <Segmented bind:value={c.video.codec} onchange={() => { c.video.encoder = 'auto'; save(); }} label="Codec" options={[
    { value: 'h264', label: 'H.264' },
    { value: 'hevc', label: 'HEVC', title: available('hevc') ? '' : 'Aucun encodeur HEVC disponible' },
    { value: 'av1', label: 'AV1', title: hwFor('av1') ? '' : 'Pas d\'encodeur AV1 matériel : encodage processeur, plus lourd' }]} />
</Row>
{#if !available(c.video.codec)}
  <p class="warn">Aucun encodeur {c.video.codec.toUpperCase()} n'a été trouvé sur ce PC : la capture utilisera H.264.</p>
{:else if !hwFor(c.video.codec)}
  <p class="warn">Pas d'encodeur matériel pour ce codec : l'encodage se fera sur le processeur et peut coûter des FPS en jeu.</p>
{/if}

<Row label="Encodeur" hint={chosen ? (chosen.hw ? `${chosen.label}, sur la carte graphique : presque aucun impact sur les FPS.` : `${chosen.label} : sur le processeur.`) : 'Détection des encodeurs…'}>
  <Select bind:value={c.video.encoder} onchange={save} width="260px" label="Encodeur"
    options={[{ value: 'auto', label: 'Automatique' }, ...forCodec.map((e) => ({ value: e.name, label: e.label }))]} />
</Row>

<Row label="Résolution" hint="Jamais d'agrandissement : une résolution plus haute que l'écran garde la taille de l'écran.">
  <Select bind:value={c.video.resolution} onchange={save} width="200px" label="Résolution" options={[
    { value: 'native', label: 'Native' }, { value: '2160', label: '4K (2160p)' }, { value: '1440', label: '1440p' }, { value: '1080', label: '1080p' },
    { value: '900', label: '900p' }, { value: '720', label: '720p' }, { value: 'custom', label: 'Personnalisée' }]} />
  {#if c.video.resolution === 'custom'}
    <input class="num small" type="number" bind:value={c.video.customWidth} onchange={save} aria-label="Largeur" />
    <span class="faint">×</span>
    <input class="num small" type="number" bind:value={c.video.customHeight} onchange={save} aria-label="Hauteur" />
  {/if}
</Row>

<Row label="Images par seconde" hint="60 i/s convient à la plupart des jeux. 120 ou plus pour les ralentis.">
  <Segmented bind:value={c.video.fps} onchange={save} label="Images par seconde" options={[30, 60, 120, 144, 240].map((v) => ({ value: v, label: String(v) }))} />
</Row>

{#if c.video.preset === 'custom' || c.video.preset === 'lossless'}
  <Row label="Contrôle du débit" hint={c.video.preset === 'lossless' ? presetHint.lossless : c.video.rateControl === 'cqp' ? 'Qualité constante : le débit varie selon la scène.' : c.video.rateControl === 'cbr' ? 'Débit constant : taille de fichier prévisible.' : 'Débit variable plafonné : le meilleur rapport qualité / taille (recommandé).'}>
    <Segmented value={rcValue} onchange={setRc} label="Contrôle du débit" options={[{ value: 'vbr', label: 'Variable (VBR)' }, { value: 'cbr', label: 'Constant (CBR)' }, { value: 'cqp', label: 'Qualité constante' }, { value: 'lossless', label: 'Sans perte' }]} />
  </Row>
  {#if c.video.preset !== 'lossless' && c.video.rateControl === 'cqp'}
    <Row label="Niveau de qualité" hint="Plus bas = meilleure qualité. 18 à 24 conseillé.">
      <Slider bind:value={c.video.quality} min={10} max={40} onchange={save} format={(v) => String(v)} label="Niveau de qualité" />
    </Row>
  {:else if c.video.preset !== 'lossless'}
    <Row label="Débit" hint="Environ 25 Mb/s pour du 1080p60 très net.">
      <Slider bind:value={c.video.bitrateKbps} min={2000} max={150000} step={1000} onchange={save} width="240px" format={(v) => `${(v / 1000).toFixed(0)} Mb/s`} label="Débit" />
    </Row>
  {/if}
{/if}

<p class="per-minute">Environ <strong class="num">{bytes(perMinute)}</strong> par minute de vidéo{c.buffer.storage === 'ram' ? `, soit ${bytes(perMinute / 60 * (c.buffer.durationSeconds + c.video.gopSeconds))} de mémoire pour le buffer` : ''}.</p>

<Row label="Image clé toutes les" hint="Plus court : découpe plus précise des clips. Plus long : fichiers un peu plus légers.">
  <Segmented bind:value={c.video.gopSeconds} onchange={save} label="Intervalle des images clés" options={[{ value: 1, label: '1 s' }, { value: 2, label: '2 s' }]} />
</Row>

<Row label="Enregistrer en MP4" hint="Les clips sont écrits en MKV (résistant aux plantages) puis convertis en MP4 sans perte, compatible partout.">
  <Toggle bind:checked={c.video.autoConvertToMp4} onchange={save} label="Enregistrer en MP4" />
</Row>

<style>
  .small { width: 84px; height: 32px; padding: 0 8px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); outline: none; }
  .warn { font-size: 12px; color: var(--warn); margin: -6px 0 10px; }
  .sub { margin: 32px 0 8px; font-size: 13px; }
  .sub.first { margin-top: 4px; }
  .cards { display: grid; grid-template-columns: repeat(4, minmax(0, 1fr)); gap: 10px; }
  .card { display: flex; flex-direction: column; gap: 6px; padding: 14px; min-height: 92px; text-align: left; border-radius: var(--r-lg); background: var(--surface); border: 1px solid var(--line); transition: border-color var(--t-fast) var(--ease), background var(--t-fast) var(--ease); }
  .card:hover { border-color: var(--line-strong); }
  .card.on { border-color: var(--accent); background: color-mix(in srgb, var(--accent) 7%, var(--surface)); }
  .card strong { font-size: 13.5px; }
  .card span { font-size: 12px; color: var(--text-2); line-height: 1.45; }
  .per-minute { margin: 6px 0 4px; font-size: 13px; color: var(--text-2); }
  .per-minute strong { color: var(--text); }
  @media (max-width: 900px) { .cards { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
