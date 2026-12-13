<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import Row from '../../components/ui/Row.svelte';
  import Button from '../../components/ui/Button.svelte';
  import Modal from '../../components/ui/Modal.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import { Download, Upload, FolderOpen, FileText, RotateCcw, RefreshCw } from '@lucide/svelte';

  const s = app.state!;
  let licenses = $state<string | null>(null);
  let confirmReset = $state(false);
  let checking = $state(false);
  const c = $derived(app.config);
  const u = $derived(app.update);
  const when = (d: string | null) => d ? new Date(d).toLocaleString('fr-FR', { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' }) : '';
  const updateHint = $derived(!u || !u.disponible
    ? 'Les mises à jour automatiques fonctionnent avec la version installée par ZunClip-Setup.exe.'
    : u.statut === 'verification' ? 'Recherche en cours…'
    : u.statut === 'telechargement' ? `Téléchargement de la version ${u.nouvelle} : ${u.progression} %`
    : u.statut === 'pret' ? `La version ${u.nouvelle} est prête.`
    : u.statut === 'ajour' ? `ZunClip est à jour${u.derniereVerif ? ` (vérifié le ${when(u.derniereVerif)})` : ''}.`
    : u.statut === 'erreur' ? `Recherche impossible : ${u.erreur}`
    : 'ZunClip demande à GitHub s\'il existe une nouvelle version, au démarrage puis toutes les 6 heures. Aucune donnée personnelle n\'est envoyée.');
  async function checkNow() { checking = true; await app.run('maj.verifier'); checking = false; }
</script>

<div class="id">
  <img src="./logo.png" alt="" width="44" height="44" />
  <div>
    <h2>ZunClip <span class="num faint">{s.version}</span></h2>
    <p class="muted">{s.portable ? 'Version portable' : 'Version installée'}. 100 % local : aucun compte, aucune publicité, aucune télémétrie.</p>
  </div>
</div>

<Row label="Mises à jour automatiques" hint="Une notification vous propose la nouvelle version dès qu'elle sort. ZunClip demande seulement à GitHub s'il en existe une : aucune donnée personnelle envoyée.">
  <Toggle bind:checked={c.general.checkForUpdates} onchange={() => app.markDirty()} label="Mises à jour automatiques" />
</Row>
<Row label="Version {u?.version ?? s.version}" hint={updateHint}>
  {#if u?.statut === 'pret'}
    <Button size="sm" variant="primary" icon={RefreshCw} onclick={() => app.installUpdate()}>Faire la mise à jour</Button>
  {:else if u?.disponible}
    <Button size="sm" icon={RefreshCw} busy={checking || u.statut === 'verification' || u.statut === 'telechargement'} onclick={checkNow}>Rechercher maintenant</Button>
  {/if}
</Row>
<Row label="Matériel" hint="{s.gpu ?? 'Carte graphique inconnue'}, {s.encoders.filter((e) => e.hw).map((e) => e.label).join(', ') || 'aucun encodeur matériel'}">
  <span></span>
</Row>
<Row label="Réglages" hint={s.paths.config}>
  <Button size="sm" icon={Upload} onclick={() => app.run('config.exporter', {}, 'Réglages exportés')}>Exporter</Button>
  <Button size="sm" icon={Download} onclick={async () => { const c = await app.run<any>('config.importer'); if (c) { app.state!.config = c; app.toast('success', 'Réglages importés'); } }}>Importer</Button>
  <Button size="sm" variant="ghost" icon={RotateCcw} onclick={() => (confirmReset = true)}>Réinitialiser</Button>
</Row>
<Row label="Journaux" hint="Si quelque chose ne fonctionne pas, exportez les journaux : ils ne contiennent ni vidéo, ni jeton, ni adresse de webhook.">
  <Button size="sm" variant="ghost" icon={FolderOpen} onclick={() => call('journaux.ouvrir')}>Ouvrir le dossier</Button>
  <Button size="sm" icon={FileText} onclick={() => app.run('journaux.exporter', {}, 'Journaux exportés')}>Exporter les journaux</Button>
</Row>
<Row label="Licences" hint="FFmpeg (LGPL 2.1), police Geist (SIL OFL 1.1), icônes Lucide (ISC), et les autres composants libres.">
  <Button size="sm" onclick={async () => (licenses = await call<string>('licences'))}>Afficher</Button>
</Row>
<Row label="Avertissement SmartScreen" hint="Windows peut afficher « Windows a protégé votre ordinateur » au premier lancement : l'application n'est pas signée par un certificat payant. Cliquez sur « Informations complémentaires » puis « Exécuter quand même ».">
  <span></span>
</Row>

{#if licenses}
  <Modal title="Licences" onclose={() => (licenses = null)} width="680px">
    <pre class="lic">{licenses}</pre>
  </Modal>
{/if}
{#if confirmReset}
  <Modal title="Réinitialiser les réglages ?" onclose={() => (confirmReset = false)} width="440px">
    <p class="muted">Tous les réglages reviennent à leurs valeurs d'origine. Les clips et la bibliothèque ne sont pas touchés.</p>
    {#snippet footer()}
      <Button variant="ghost" onclick={() => (confirmReset = false)}>Annuler</Button>
      <Button variant="danger" onclick={async () => { const c = await app.run<any>('config.defaut'); if (c) app.state!.config = c; confirmReset = false; }}>Réinitialiser</Button>
    {/snippet}
  </Modal>
{/if}

<style>
  .id { display: flex; align-items: center; gap: 16px; padding: 8px 0 20px; }
  .id h2 { font-size: 16px; }
  .id p { margin-top: 2px; }
  .lic { white-space: pre-wrap; font-family: var(--mono); font-size: 12px; line-height: 1.6; color: var(--text-2); margin: 0; user-select: text; }
</style>
