<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import Row from '../../components/ui/Row.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Segmented from '../../components/ui/Segmented.svelte';
  import Slider from '../../components/ui/Slider.svelte';

  const c = $derived(app.config);
  const save = () => app.markDirty();
</script>

<h3 class="sub first">Apparence</h3>
<Row label="Thème">
  <Segmented bind:value={c.ui.theme} onchange={() => { app.applyTheme(); save(); }} label="Thème" options={[{ value: 'dark', label: 'Sombre' }, { value: 'light', label: 'Clair' }]} />
</Row>

<h3 class="sub">Démarrage</h3>
<Row label="Lancer avec Windows" hint="Sans droits administrateur. Le buffer est prêt avant même d'ouvrir un jeu.">
  <Toggle bind:checked={c.ui.startWithWindows} onchange={save} label="Lancer avec Windows" />
</Row>
<Row label="Démarrer réduit" hint="Au démarrage de Windows, seule l'icône près de l'horloge apparaît.">
  <Toggle bind:checked={c.ui.startMinimized} onchange={save} label="Démarrer réduit" disabled={!c.ui.startWithWindows} />
</Row>
<Row label="Fermer la fenêtre garde l'enregistrement actif" hint="La croix réduit dans la zone de notification. Pour quitter : clic droit sur l'icône, Quitter.">
  <Toggle bind:checked={c.ui.closeToTray} onchange={save} label="Réduire à la fermeture" />
</Row>

<h3 class="sub">Notifications</h3>
<Row label="Afficher une notification" hint="Petite vignette en bas à droite qui ne prend jamais le focus du jeu.">
  <Toggle bind:checked={c.notifications.popup} onchange={() => { c.notifications.enabled = c.notifications.popup || c.notifications.sound; save(); }} label="Notification visuelle" />
</Row>
<Row label="Son de confirmation" hint="Attention : le son passe par la sortie audio de Windows, il sera donc entendu dans les clips suivants. La notification visuelle, elle, n'apparaît jamais dans les vidéos.">
  {#if c.notifications.sound}<Slider bind:value={c.notifications.soundVolume} min={0.05} max={1} step={0.05} width="140px" onchange={save} format={(v) => `${Math.round(v * 100)} %`} label="Volume" />{/if}
  <Toggle bind:checked={c.notifications.sound} onchange={() => { c.notifications.enabled = c.notifications.popup || c.notifications.sound; save(); }} label="Son" />
</Row>

<h3 class="sub">Performances</h3>
<Row label="Mode PC modeste" hint="Capture plafonnée à 30 images par seconde et 720p, encodage le plus rapide.">
  <Toggle bind:checked={c.general.lowEndMode} onchange={save} label="Mode PC modeste" />
</Row>
<Row label="Sur batterie" hint="Pour les portables, quand le chargeur est débranché.">
  <Segmented bind:value={c.general.onBattery} onchange={save} label="Sur batterie" options={[{ value: 'nothing', label: 'Rien changer' }, { value: 'reduceQuality', label: 'Mode modeste' }, { value: 'pause', label: 'Mettre en pause' }]} />
</Row>
<Row label="Priorité basse" hint="L'interface et les exports passent après le jeu. La capture garde sa propre priorité temps réel.">
  <Toggle bind:checked={c.general.lowProcessPriority} onchange={save} label="Priorité basse" />
</Row>
<Row label="Pause quand la session est verrouillée">
  <Toggle bind:checked={c.general.pauseOnLock} onchange={save} label="Pause au verrouillage" />
</Row>

<style>
  .sub { margin: 32px 0 4px; font-size: 13px; }
  .sub.first { margin-top: 8px; }
</style>
