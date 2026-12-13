<script module lang="ts">
  import { siDiscord, siYoutube, siTiktok, siReddit, siFacebook, siX } from 'simple-icons';

  export type Platform = 'discord' | 'youtube' | 'tiktok' | 'reddit' | 'facebook' | 'x';
  /** Plateformes : format préparé par ZunClip, puis page d'envoi ouverte par l'utilisateur. Rien n'est publié à sa place. */
  export const PLATFORMS: Record<Platform, { name: string; icon: { path: string; hex: string }; preset: string; title: string; desc: string }> = {
    discord: { name: 'Discord', icon: siDiscord, preset: 'discord-10', title: 'Envoyer sur Discord', desc: 'Compressé à la bonne taille, puis copié : colle-le (Ctrl+V) ou glisse-le dans la conversation.' },
    youtube: { name: 'YouTube', icon: siYoutube, preset: 'youtube-1080', title: 'Mettre sur YouTube', desc: 'Vidéo 1080p. La page d\'envoi de YouTube s\'ouvre : glisse le fichier dedans.' },
    tiktok: { name: 'TikTok', icon: siTiktok, preset: 'tiktok', title: 'Poster sur TikTok', desc: 'Format vertical 9:16, cadré comme dans l\'onglet Vertical du montage.' },
    reddit: { name: 'Reddit', icon: siReddit, preset: 'youtube-1080', title: 'Poster sur Reddit', desc: 'Vidéo 1080p, prête pour un post Reddit.' },
    facebook: { name: 'Facebook', icon: siFacebook, preset: 'youtube-1080', title: 'Partager sur Facebook', desc: 'Vidéo 1080p, prête à publier sur Facebook.' },
    x: { name: 'X', icon: siX, preset: 'twitter', title: 'Poster sur X', desc: 'Vidéo au format accepté par X (2 min 20 au plus pour un compte gratuit).' },
  };
</script>

<script lang="ts">
  // Fenêtre « Partager vers… » : on choisit la plateforme, ZunClip prépare la vidéo au bon format.
  // À la fin, la carte « Export terminé » propose d'ouvrir la page d'envoi et de glisser le fichier.
  import { app } from '../lib/app.svelte';
  import type { Media, Project } from '../lib/types';
  import Modal from './ui/Modal.svelte';
  import Button from './ui/Button.svelte';
  import Segmented from './ui/Segmented.svelte';
  import { ImageIcon } from '@lucide/svelte';

  let { media, project, onclose }: { media: Media; project?: Project; onclose: () => void } = $props();

  let platform = $state<Platform>((localStorage.getItem('dernier-partage') as Platform) ?? 'discord');
  let discordSize = $state(localStorage.getItem('partage-discord-taille') ?? 'discord-10');
  const p = $derived(PLATFORMS[platform]);
  const presetId = $derived(platform === 'discord' ? discordSize : p.preset);
  const fileName = $derived(media.path.split(/[\\/]/).pop() ?? media.name);
  let busy = $state(false);
  let imgOk = $state(true);

  async function go() {
    const preset = app.state!.presets.find((x) => x.id === presetId);
    if (!preset) { app.toast('error', 'Format introuvable.'); return; }
    busy = true;
    localStorage.setItem('dernier-partage', platform);
    localStorage.setItem('partage-discord-taille', discordSize);
    // Format vertical : le cadrage choisi dans le montage s'applique
    const projet = project ? $state.snapshot(project) : undefined;
    const job = await app.run<any>('export.lancer', { id: media.id, prereglage: { ...preset }, projet });
    busy = false;
    if (job) {
      app.shareJobs[job.id] = platform;
      app.toast('success', `Préparation pour ${p.name} lancée. Tu peux continuer à jouer.`);
      onclose();
    }
  }
</script>

<Modal title="Partager vers…" {onclose} width="520px">
  <div class="body">
    <div class="file faint" title={media.path}>{fileName}</div>
    <div class="thumb">
      {#if media.thumb && imgOk}<img src={media.thumb} alt="" onerror={() => (imgOk = false)} />{:else}<ImageIcon size={28} strokeWidth={1.4} />{/if}
    </div>
    <p class="lead">Choisis où partager, puis clique sur « Continuer ».</p>
    <div class="platforms" role="radiogroup" aria-label="Plateforme">
      {#each Object.entries(PLATFORMS) as [id, pl]}
        <button role="radio" aria-checked={platform === id} aria-label={pl.name} title={pl.name} class:on={platform === id}
          style:--brand="#{pl.icon.hex === '000000' ? 'eceef1' : pl.icon.hex}" style:--on="#{pl.icon.hex}" onclick={() => (platform = id as Platform)}>
          <svg viewBox="0 0 24 24" width="22" height="22" aria-hidden="true"><path d={pl.icon.path} fill="currentColor" /></svg>
        </button>
      {/each}
    </div>
    <div class="info">
      <strong>{p.title}</strong>
      <span class="muted">{p.desc}</span>
      {#if platform === 'discord'}
        <div class="size">
          <span class="faint">Taille maximale</span>
          <Segmented bind:value={discordSize} size="sm" label="Taille Discord" options={[
            { value: 'discord-10', label: '10 Mo' }, { value: 'discord-25', label: '25 Mo' },
            { value: 'discord-50', label: '50 Mo (Nitro Basic)' }, { value: 'discord-500', label: '500 Mo (Nitro)' }]} />
        </div>
      {/if}
    </div>
  </div>
  {#snippet footer()}
    <Button variant="ghost" onclick={onclose}>Annuler</Button>
    <Button variant="primary" busy={busy} onclick={go}>Continuer</Button>
  {/snippet}
</Modal>

<style>
  .body { display: flex; flex-direction: column; gap: 14px; }
  .file { align-self: flex-end; font-size: 12px; max-width: 70%; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .thumb { align-self: center; width: 300px; aspect-ratio: 16 / 9; border-radius: var(--r-lg); overflow: hidden; background: var(--bg); border: 1px solid var(--line); display: grid; place-items: center; color: var(--text-3); }
  .thumb img { width: 100%; height: 100%; object-fit: cover; }
  .lead { margin: 4px 0 0; color: var(--text-2); }
  .platforms { display: flex; gap: 12px; justify-content: space-between; }
  .platforms button { width: 52px; height: 52px; border-radius: 50%; display: grid; place-items: center; background: var(--raised); color: var(--text-2); border: 2px solid transparent; transition: background var(--t-fast) var(--ease), color var(--t-fast) var(--ease), border-color var(--t-fast) var(--ease); }
  .platforms button:hover { color: var(--brand); }
  .platforms button.on { color: #fff; background: var(--on); border-color: color-mix(in srgb, var(--brand) 55%, transparent); }
  .info { display: flex; flex-direction: column; gap: 4px; padding: 14px 16px; border-radius: var(--r-lg); background: var(--bg); border: 1px solid var(--line); }
  .info .muted { font-size: 13px; line-height: 1.5; }
  .size { display: flex; flex-direction: column; gap: 6px; margin-top: 8px; }
  .size .faint { font-size: 12px; }
</style>
