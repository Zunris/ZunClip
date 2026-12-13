<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import { bytes, duration } from '../../lib/format';
  import Row from '../../components/ui/Row.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Slider from '../../components/ui/Slider.svelte';
  import Button from '../../components/ui/Button.svelte';
  import DiskSpace from '../../components/DiskSpace.svelte';
  import { bytesPerSecond } from '../../lib/estimate';

  const c = $derived(app.config);
  const save = () => app.markDirty();

  // Curseur non linéaire : précis sur les courtes durées (10 s à 20 min).
  const steps = [10, 15, 20, 30, 45, 60, 90, 120, 180, 240, 300, 420, 600, 900, 1200];
  let idx = $state(Math.max(0, steps.findIndex((s) => s >= c.buffer.durationSeconds)));
  function setIdx(i: number) { c.buffer.durationSeconds = steps[i]; save(); }

  // Estimation en direct depuis les réglages (même calcul que le moteur)
  const perSecond = $derived(bytesPerSecond(app.state!, c));
  const estimate = $derived(perSecond * (c.buffer.durationSeconds + c.video.gopSeconds));
  const ramGb = $derived(app.state?.memoryGb ?? 16);
  const tooMuchRam = $derived(c.buffer.storage === 'ram' && estimate > ramGb * 1e9 * 0.25);
  const humanDuration = (s: number) => s < 60 ? `${s} s` : s % 60 ? duration(s) : `${s / 60} min`;
</script>

<Row label="Replay buffer" hint="Garde en permanence les dernières secondes de jeu pour pouvoir les sauvegarder après coup.">
  <Toggle bind:checked={c.buffer.enabled} onchange={save} label="Replay buffer" />
</Row>

<Row label="Durée gardée" hint="Mémoire ou disque utilisés en continu, pas un fichier.">
  <Slider bind:value={idx} min={0} max={steps.length - 1} step={1} width="260px" oninput={setIdx} format={() => humanDuration(c.buffer.durationSeconds)} label="Durée gardée" />
</Row>

<Row label="Stockage" hint={c.buffer.storage === 'ram' ? 'Le plus rapide, aucune écriture disque.' : 'Pour les longues durées : écrit dans des fichiers temporaires effacés automatiquement.'}>
  <Segmented bind:value={c.buffer.storage} onchange={save} label="Stockage" options={[{ value: 'ram', label: 'Mémoire vive' }, { value: 'disk', label: 'Disque' }]} />
</Row>

<div class="estimate" class:warn={tooMuchRam}>
  <div>
    <span class="big num">{bytes(estimate)}</span>
    <span class="muted">{c.buffer.storage === 'ram' ? 'de mémoire vive' : 'sur le disque'} pour {humanDuration(c.buffer.durationSeconds)} avec les réglages vidéo actuels</span>
  </div>
  {#if tooMuchRam}<p>C'est beaucoup pour {ramGb.toLocaleString('fr-FR')} Go de mémoire : passez au stockage sur disque ou baissez la durée.</p>{/if}
</div>

{#if c.buffer.storage === 'disk'}
  <Row label="Dossier temporaire" hint={c.buffer.diskFolder || 'Par défaut : dossier local de ZunClip. Un SSD est conseillé.'}>
    <Button size="sm" onclick={async () => { const d = await call<string | null>('dialogue.dossier', { titre: 'Dossier du buffer' }); if (d) { c.buffer.diskFolder = d; save(); } }}>Choisir</Button>
    {#if c.buffer.diskFolder}<Button size="sm" variant="ghost" onclick={() => { c.buffer.diskFolder = ''; save(); }}>Par défaut</Button>{/if}
  </Row>
{/if}

<Row label="Durée d'un clip" hint="Ce que garde le raccourci principal. D'autres raccourcis peuvent sauvegarder d'autres durées (Paramètres, Raccourcis).">
  <Segmented value={[15, 30, 60, 120, 0].includes(c.buffer.defaultClipSeconds) ? c.buffer.defaultClipSeconds : -1} label="Durée d'un clip"
    onchange={(v) => { if (v !== -1) { c.buffer.defaultClipSeconds = v; if (v > c.buffer.durationSeconds) c.buffer.durationSeconds = v; save(); } else if ([15, 30, 60, 120, 0].includes(c.buffer.defaultClipSeconds)) { c.buffer.defaultClipSeconds = 45; save(); } }}
    options={[{ value: 15, label: '15 s' }, { value: 30, label: '30 s' }, { value: 60, label: '1 min' }, { value: 120, label: '2 min' }, { value: 0, label: 'Tout' }, { value: -1, label: 'Autre' }]} />
  {#if ![15, 30, 60, 120, 0].includes(c.buffer.defaultClipSeconds)}
    <input class="num secs" type="number" min="5" max="1200" bind:value={c.buffer.defaultClipSeconds}
      onchange={() => { c.buffer.defaultClipSeconds = Math.max(5, Math.min(1200, Math.round(c.buffer.defaultClipSeconds))); if (c.buffer.defaultClipSeconds > c.buffer.durationSeconds) c.buffer.durationSeconds = c.buffer.defaultClipSeconds; save(); }} aria-label="Durée en secondes" />
    <span class="faint">s</span>
  {/if}
</Row>

<h3 class="sub">Stockage des clips</h3>
<DiskSpace />

<Row label="Continuer après le raccourci" hint="Le clip inclut aussi les secondes qui suivent l'appui, pour ne pas couper la fin d'une action.">
  <Segmented bind:value={c.buffer.saveAfterSeconds} onchange={save} label="Secondes après" options={[0, 3, 5, 10].map((v) => ({ value: v, label: v ? `${v} s` : 'Non' }))} />
</Row>

<style>
  .estimate { margin: 0 0 8px; padding: 14px 16px; border-radius: var(--r-lg); background: var(--surface); border: 1px solid var(--line); }
  .estimate > div { display: flex; align-items: baseline; gap: 10px; flex-wrap: wrap; }
  .big { font-size: 18px; font-weight: 500; }
  .secs { width: 72px; height: 32px; padding: 0 8px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); outline: none; }
  .estimate.warn { border-color: color-mix(in srgb, var(--warn) 40%, transparent); background: var(--warn-soft); }
  .estimate p { color: var(--warn); font-size: 12px; margin-top: 6px; }
  .sub { margin: 32px 0 8px; font-size: 13px; }
</style>
