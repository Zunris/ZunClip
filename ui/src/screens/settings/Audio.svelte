<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call, on } from '../../lib/bridge';
  import type { AudioSource, AudioSourceKind, Level } from '../../lib/types';
  import { db } from '../../lib/format';
  import Row from '../../components/ui/Row.svelte';
  import Select from '../../components/ui/Select.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Slider from '../../components/ui/Slider.svelte';
  import Button from '../../components/ui/Button.svelte';
  import Meter from '../../components/ui/Meter.svelte';
  import Kbd from '../../components/ui/Kbd.svelte';
  import { Gamepad2, AppWindow, Speaker, Mic, MonitorSpeaker, ChevronDown, Volume2, VolumeX, Plus, Trash2, X } from '@lucide/svelte';
  import { slide } from 'svelte/transition';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  let levels = $state<Record<string, Level>>({});
  let open = $state<string | null>(null);
  let apps = $state<{ exe: string; name: string }[]>([]);
  let capturing = $state<string | null>(null);
  const devices = $derived(app.state!.audio);

  $effect(() => {
    call('audio.vumetres', { actif: true });
    const off = on('niveaux', (list: Level[] | null) => {
      const map: Record<string, Level> = {};
      for (const l of list ?? []) map[l.id] = l;
      levels = map;
    });
    call('applications').then((a) => (apps = a));
    return () => { off(); call('audio.vumetres', { actif: false }); };
  });

  const icons: Record<AudioSourceKind, any> = { activeGame: Gamepad2, application: AppWindow, outputDevice: Speaker, inputDevice: Mic, systemExceptSelf: MonitorSpeaker };
  const outName = (id: string) => id === 'default' ? 'Sortie par défaut de Windows' : devices.outputs.find((d) => d.id === id)?.name ?? 'Périphérique débranché';
  const perApp = (s: AudioSource) => s.kind === 'activeGame' || s.kind === 'application' || s.kind === 'systemExceptSelf';
  const allOutputs: Partial<Record<AudioSourceKind, string>> = {
    activeGame: 'Toutes les sorties, seulement le jeu', application: 'Toutes les sorties, seulement ces applications', systemExceptSelf: 'Toutes les sorties, tout sauf ZunClip',
  };
  function describe(s: AudioSource): string {
    if (perApp(s) && s.outputDeviceId) return outName(s.outputDeviceId);
    switch (s.kind) {
      case 'activeGame': return 'Le jeu détecté au premier plan, sans les autres sons';
      case 'application': return s.processNames.split(';').filter(Boolean).join(', ') || 'Aucune application choisie';
      case 'systemExceptSelf': return 'Tous les sons du PC sauf ceux de ZunClip';
      case 'outputDevice': return outName(s.deviceId);
      case 'inputDevice': return s.deviceId === 'communications' ? 'Micro de communication de Windows' : s.deviceId === 'default' ? 'Micro par défaut de Windows' : devices.inputs.find((d) => d.id === s.deviceId)?.name ?? 'Micro débranché';
    }
  }
  function setGain(s: AudioSource, v: number) { s.gainDb = v; call('audio.gain', { source: s.id, db: v }); save(); }
  function toggleMute(s: AudioSource) { s.muted = !s.muted; call('audio.muet', { source: s.id, muet: s.muted }); save(); }
  function add(kind: AudioSourceKind) {
    const names: Record<AudioSourceKind, string> = { activeGame: 'Game', application: 'Application', outputDevice: 'Sortie audio', inputDevice: 'Mic', systemExceptSelf: 'Aux' };
    const s: AudioSource = { id: Math.random().toString(36).slice(2, 10), name: names[kind], kind, deviceId: 'default', outputDeviceId: '', processNames: '', enabled: true, inMix: true,
      gainDb: 0, muted: false, pushToTalk: false, pushToTalkKey: 'Mouse5', pushToTalkReleaseMs: 200, noiseSuppression: kind === 'inputDevice', noiseGate: false, gateThresholdDb: -45, compressor: false };
    c.audio.sources = [...c.audio.sources, s];
    open = s.id;
    save();
  }
  function remove(s: AudioSource) { c.audio.sources = c.audio.sources.filter((x) => x.id !== s.id); save(); }
  function addApp(s: AudioSource, exe: string) {
    const list = s.processNames.split(';').filter(Boolean);
    if (!list.includes(exe)) { s.processNames = [...list, exe].join(';'); if (s.name === 'Application') s.name = apps.find((a) => a.exe === exe)?.name ?? exe; save(); }
  }
  function removeApp(s: AudioSource, exe: string) { s.processNames = s.processNames.split(';').filter((x) => x && x !== exe).join(';'); save(); }
  async function captureKey(s: AudioSource) {
    capturing = s.id;
    const k = await call<string | null>('raccourci.capturer');
    capturing = null;
    if (k) { s.pushToTalkKey = k; save(); }
  }
  // SteelSeries Sonar : chaque canal (Gaming, Chat, Aux, Microphone) devient une piste.
  const sonar = $derived({
    game: devices.outputs.find((d) => /Sonar - Gaming/i.test(d.name)),
    chat: devices.outputs.find((d) => /Sonar - Chat/i.test(d.name)),
    aux: devices.outputs.find((d) => /Sonar - Aux/i.test(d.name)),
    mic: devices.inputs.find((d) => /Sonar - Microphone/i.test(d.name)),
  });
  const sonarUsed = $derived(!!sonar.game && c.audio.sources.some((s) => s.outputDeviceId === sonar.game!.id));
  function useSonar() {
    const list = [...c.audio.sources];
    const pick = (kind: AudioSourceKind, name: string, pred: (s: AudioSource) => boolean = () => true) => {
      let s = list.find((x) => x.kind === kind && pred(x));
      if (!s) { add(kind); s = c.audio.sources[c.audio.sources.length - 1]; list.push(s); }
      s.name = name; s.enabled = true; s.inMix = true;
      return s;
    };
    if (sonar.game) pick('activeGame', 'Game').outputDeviceId = sonar.game.id;
    if (sonar.chat) pick('application', 'Chat', (x) => /discord/i.test(x.processNames)).outputDeviceId = sonar.chat.id;
    if (sonar.mic) pick('inputDevice', 'Mic').deviceId = sonar.mic.id;
    if (sonar.aux) pick('systemExceptSelf', 'Aux').outputDeviceId = sonar.aux.id;
    open = null;
    save();
  }
  const trackCount = $derived(c.audio.sources.filter((s) => s.enabled).length + (c.audio.mixTrack && c.audio.sources.filter((s) => s.enabled).length > 1 ? 1 : 0));
</script>

<p class="lead muted">Chaque source est enregistrée sur sa propre piste, en plus d'une piste « Mix » qui les réunit. Vous pourrez rééquilibrer les volumes au montage.</p>

{#if !devices.perApp}
  <p class="warn">Votre version de Windows ne permet pas la capture par application : le son du PC est enregistré en une seule piste.</p>
{/if}

{#if sonar.game && sonar.chat && !sonarUsed}
  <div class="sonar">
    <div><strong>SteelSeries Sonar détecté</strong><span class="faint small">Enregistrer chaque canal Sonar sur sa piste : Game, Chat, Mic et Aux.</span></div>
    <Button size="sm" variant="primary" onclick={useSonar}>Utiliser les canaux Sonar</Button>
  </div>
{/if}

<div class="mixer">
  {#each c.audio.sources as s (s.id)}
    {@const Icon = icons[s.kind]}
    {@const l = levels[s.id]}
    <div class="src" class:off={!s.enabled} class:expanded={open === s.id}>
      <div class="strip">
        <Toggle bind:checked={s.enabled} onchange={save} label="Activer {s.name}" />
        <span class="kind"><Icon size={16} strokeWidth={1.6} /></span>
        <button class="name" onclick={() => (open = open === s.id ? null : s.id)} aria-expanded={open === s.id}>
          <span class="n">{s.name}</span>
          <span class="d faint">{l?.status || describe(s)}</span>
        </button>
        <div class="meter">
          {#if s.enabled}
            <Meter peak={l?.peak ?? -90} rms={l?.rms ?? -90} muted={s.muted || l?.muted} />
            <span class="num lvl">{l ? db(l.peak) : '−∞'}</span>
          {:else}<span class="faint small">Désactivée</span>{/if}
        </div>
        <button class="icon" class:muted={s.muted} onclick={() => toggleMute(s)} title={s.muted ? 'Réactiver' : 'Couper'} aria-label={s.muted ? 'Réactiver' : 'Couper'}>
          {#if s.muted}<VolumeX size={16} strokeWidth={1.75} />{:else}<Volume2 size={16} strokeWidth={1.75} />{/if}
        </button>
        <button class="icon" onclick={() => (open = open === s.id ? null : s.id)} aria-label="Réglages de {s.name}"><ChevronDown size={16} strokeWidth={1.75} class={open === s.id ? 'rot' : ''} /></button>
      </div>

      {#if open === s.id}
        <div class="details" transition:slide={{ duration: 180 }}>
          <div class="grid">
            <label class="f"><span>Nom de la piste</span><input bind:value={s.name} onchange={save} spellcheck="false" /></label>
            <div class="f"><span>Gain</span><Slider value={s.gainDb} min={-30} max={36} step={0.5} width="240px" oninput={(v) => setGain(s, v)} format={(v) => `${db(v)} dB`} label="Gain" /></div>
          </div>

          {#if perApp(s)}
            <div class="f"><span>Sortie audio</span>
              <Select bind:value={s.outputDeviceId} onchange={save} width="100%" label="Sortie audio de {s.name}"
                options={[{ value: '', label: allOutputs[s.kind] ?? 'Toutes les sorties' }, { value: 'default', label: 'Sortie par défaut de Windows (suit les changements)' }, ...devices.outputs.map((d) => ({ value: d.id, label: d.name }))]} />
              {#if s.outputDeviceId}
                <span class="faint small">Tout ce qui joue sur cette sortie est enregistré : Windows ne sait pas isoler une application sur une sortie précise.{#if !/Sonar/i.test(describe(s))} Avec SteelSeries Sonar, choisissez par exemple « Sonar - Gaming » pour le jeu et « Sonar - Chat » pour Discord.{/if}</span>
              {/if}
            </div>
          {/if}

          {#if s.kind === 'outputDevice'}
            <div class="f"><span>Sortie audio</span>
              <Select bind:value={s.deviceId} onchange={save} width="100%" label="Sortie audio"
                options={[{ value: 'default', label: 'Sortie par défaut de Windows (suit les changements)' }, ...devices.outputs.map((d) => ({ value: d.id, label: d.name }))]} />
            </div>
          {:else if s.kind === 'inputDevice'}
            <div class="f"><span>Micro</span>
              <Select bind:value={s.deviceId} onchange={save} width="100%" label="Micro"
                options={[{ value: 'communications', label: 'Micro de communication de Windows' }, { value: 'default', label: 'Micro par défaut de Windows' }, ...devices.inputs.map((d) => ({ value: d.id, label: d.name }))]} />
            </div>
          {:else if s.kind === 'application' && !s.outputDeviceId}
            <div class="f"><span>Applications</span>
              <div class="apps">
                {#each s.processNames.split(';').filter(Boolean) as exe}
                  <span class="chip">{exe}<button aria-label="Retirer {exe}" onclick={() => removeApp(s, exe)}><X size={12} /></button></span>
                {/each}
                <Select value="" width="240px" label="Ajouter une application" onchange={(v) => v && addApp(s, v)}
                  options={[{ value: '', label: 'Ajouter une application ouverte' }, ...apps.map((a) => ({ value: a.exe, label: a.name }))]} />
              </div>
              <span class="faint small">Les processus enfants sont inclus (Discord, navigateurs). L'application peut être lancée après le buffer.</span>
            </div>
          {/if}

          {#if s.kind === 'inputDevice'}
            <div class="micfx">
              <Row label="Réduction du bruit" hint={app.state!.rnnoise ? 'RNNoise : supprime ventilateur, clavier et souffle.' : 'Débruiteur spectral. Pour RNNoise, déposez un modèle .rnnn dans le dossier « modeles ».'}>
                <Toggle bind:checked={s.noiseSuppression} onchange={save} label="Réduction du bruit" />
              </Row>
              <Row label="Noise gate" hint="Coupe le micro sous un seuil (respiration, bruit de fond).">
                {#if s.noiseGate}<Slider bind:value={s.gateThresholdDb} min={-70} max={-20} width="160px" onchange={save} format={(v) => `${db(v)} dB`} label="Seuil" />{/if}
                <Toggle bind:checked={s.noiseGate} onchange={save} label="Noise gate" />
              </Row>
              <Row label="Compresseur" hint="Égalise le volume de la voix : moins de pics, plus de présence.">
                <Toggle bind:checked={s.compressor} onchange={save} label="Compresseur" />
              </Row>
              <Row label="Push-to-talk" hint={s.pushToTalk ? 'Le micro n\'est enregistré que pendant l\'appui (plus 200 ms).' : 'Le micro est enregistré en continu.'}>
                {#if s.pushToTalk}
                  <Button size="sm" onclick={() => captureKey(s)}>{#if capturing === s.id}Appuyez sur une touche…{:else}<Kbd keys={s.pushToTalkKey} />{/if}</Button>
                {/if}
                <Toggle bind:checked={s.pushToTalk} onchange={save} label="Push-to-talk" />
              </Row>
            </div>
          {/if}

          <div class="foot">
            <label class="check"><input type="checkbox" bind:checked={s.inMix} onchange={save} /> Inclure dans la piste Mix</label>
            <Button size="sm" variant="ghost" icon={Trash2} onclick={() => remove(s)}>Supprimer la source</Button>
          </div>
        </div>
      {/if}
    </div>
  {/each}
</div>

<div class="addrow">
  <span class="faint">Ajouter</span>
  <Button size="sm" icon={AppWindow} onclick={() => add('application')}>Application</Button>
  <Button size="sm" icon={Mic} onclick={() => add('inputDevice')}>Micro</Button>
  <Button size="sm" icon={Speaker} onclick={() => add('outputDevice')}>Sortie audio</Button>
  {#if !c.audio.sources.some((s) => s.kind === 'activeGame')}<Button size="sm" icon={Gamepad2} onclick={() => add('activeGame')}>Jeu actif</Button>{/if}
  {#if !c.audio.sources.some((s) => s.kind === 'systemExceptSelf')}<Button size="sm" icon={MonitorSpeaker} onclick={() => add('systemExceptSelf')}>Reste du PC</Button>{/if}
</div>

<h3 class="sub">Encodage</h3>
<Row label="Piste Mix" hint="Une piste supplémentaire qui réunit toutes les sources, lue par défaut par les lecteurs.">
  <Toggle bind:checked={c.audio.mixTrack} onchange={save} label="Piste Mix" />
</Row>
<Row label="Format audio" hint={c.audio.codec === 'flac' ? 'Sans perte, environ 900 kb/s par piste.' : c.audio.codec === 'opus' ? 'Excellent à débit réduit. Lu partout sauf par quelques anciens éditeurs.' : 'Compatible avec tout.'}>
  <Segmented bind:value={c.audio.codec} onchange={save} label="Format audio" options={[{ value: 'aac', label: 'AAC' }, { value: 'opus', label: 'Opus' }, { value: 'flac', label: 'FLAC' }]} />
</Row>
{#if c.audio.codec !== 'flac'}
  <Row label="Débit par piste">
    <Segmented bind:value={c.audio.bitrateKbps} onchange={save} label="Débit" options={[96, 128, 160, 192, 256, 320].map((v) => ({ value: v, label: String(v) }))} />
    <span class="faint small">kb/s</span>
  </Row>
{/if}
<p class="faint small total">{trackCount} piste{trackCount > 1 ? 's' : ''} audio par clip.</p>

<style>
  .lead { margin-bottom: 20px; line-height: 1.6; max-width: 640px; }
  .warn { color: var(--warn); font-size: 12px; margin-bottom: 12px; }
  .sonar { display: flex; align-items: center; justify-content: space-between; gap: 16px; padding: 12px 16px; margin-bottom: 12px; border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); }
  .sonar div { display: flex; flex-direction: column; gap: 2px; }
  .mixer { border: 1px solid var(--line); border-radius: var(--r-lg); overflow: hidden; }
  .src { border-top: 1px solid var(--line); background: var(--surface); }
  .src:first-child { border-top: 0; }
  .src.off .kind, .src.off .n { opacity: 0.5; }
  .strip { display: grid; grid-template-columns: auto auto minmax(160px, 1fr) minmax(180px, 1.1fr) auto auto; align-items: center; gap: 14px; padding: 12px 12px 12px 16px; }
  .kind { color: var(--text-2); display: grid; }
  .name { display: flex; flex-direction: column; text-align: left; min-width: 0; }
  .n { font-weight: 500; }
  .d { font-size: 12px; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .meter { display: flex; align-items: center; gap: 10px; }
  .lvl { font-size: 11px; color: var(--text-2); width: 40px; text-align: right; }
  .small { font-size: 12px; }
  .icon { width: 28px; height: 28px; display: grid; place-items: center; border-radius: var(--r); color: var(--text-2); }
  .icon:hover { background: var(--raised); color: var(--text); }
  .icon.muted { color: var(--rec); }
  .icon :global(.rot) { transform: rotate(180deg); }
  .icon :global(svg) { transition: transform var(--t) var(--ease); }
  .details { padding: 4px 16px 16px 62px; display: flex; flex-direction: column; gap: 14px; }
  .grid { display: grid; grid-template-columns: 1fr 1fr; gap: 16px; }
  .f { display: flex; flex-direction: column; gap: 6px; min-width: 0; }
  .f > span:first-child { font-size: 12px; color: var(--text-2); }
  .f input { height: 32px; padding: 0 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; }
  .f input:focus { border-color: var(--line-strong); }
  .apps { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
  .chip { display: inline-flex; align-items: center; gap: 4px; height: 28px; padding: 0 4px 0 10px; border-radius: var(--r); background: var(--raised); border: 1px solid var(--line); }
  .chip button { width: 20px; height: 20px; display: grid; place-items: center; color: var(--text-3); border-radius: var(--r-sm); }
  .chip button:hover { color: var(--text); background: var(--hover); }
  .micfx { border-top: 1px solid var(--line); }
  .micfx :global(.row) { min-height: 52px; padding: 10px 0; }
  .foot { display: flex; justify-content: space-between; align-items: center; padding-top: 4px; }
  .check { display: inline-flex; align-items: center; gap: 8px; color: var(--text-2); }
  .check input { accent-color: var(--accent); width: 14px; height: 14px; }
  .addrow { display: flex; align-items: center; gap: 8px; margin: 12px 0 0; }
  .sub { margin: 36px 0 4px; font-size: 13px; }
  .total { margin-top: 4px; }
</style>
