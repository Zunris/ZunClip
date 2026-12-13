<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import Row from '../../components/ui/Row.svelte';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Button from '../../components/ui/Button.svelte';
  import { Copy, RefreshCw } from '@lucide/svelte';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  const base = $derived(`http://127.0.0.1:${c.api.port}`);
  const copy = (t: string) => navigator.clipboard.writeText(t).then(() => app.toast('success', 'Copié'));
  function newToken() {
    const a = new Uint8Array(16);
    crypto.getRandomValues(a);
    c.api.token = [...a].map((b) => b.toString(16).padStart(2, '0')).join('');
    save();
  }
  const webhookOk = $derived(!c.share.discordWebhookUrl || /^https:\/\/(canary\.|ptb\.)?discord(app)?\.com\/api\/webhooks\//.test(c.share.discordWebhookUrl));
</script>

<h3 class="sub first">API locale</h3>
<p class="muted small">Pour piloter ZunClip depuis un Stream Deck, AutoHotkey ou un script. Elle n'écoute que sur cet ordinateur (127.0.0.1) et exige un jeton.</p>
<Row label="Activer l'API locale">
  <Toggle bind:checked={c.api.enabled} onchange={save} label="API locale" />
</Row>
{#if c.api.enabled}
  <Row label="Port">
    <input class="num field port" type="number" min="1024" max="65535" bind:value={c.api.port} onchange={save} aria-label="Port" />
  </Row>
  <Row label="Jeton" hint="À joindre à chaque requête. Régénérez-le s'il a été partagé.">
    <code class="tok">{c.api.token}</code>
    <Button size="sm" variant="ghost" icon={Copy} title="Copier" onclick={() => copy(c.api.token)} />
    <Button size="sm" variant="ghost" icon={RefreshCw} title="Nouveau jeton" onclick={newToken} />
  </Row>
  <div class="examples">
    {#each [['Sauvegarder un clip de 30 s', `POST ${base}/api/clip?secondes=30`], ['Enregistrement (marche / arrêt)', `POST ${base}/api/enregistrement`], ['Capture d\'écran', `POST ${base}/api/capture`], ['Marqueur', `POST ${base}/api/marqueur`], ['Micro', `POST ${base}/api/micro`], ['État', `GET ${base}/api/etat`], ['Événements en direct', `WebSocket ${base.replace('http', 'ws')}/api/evenements`]] as [l, u]}
      <div class="ex"><span class="muted">{l}</span><code>{u}</code><Button size="sm" variant="ghost" icon={Copy} title="Copier" onclick={() => copy(`${u.split(' ')[1]}${u.includes('?') ? '&' : '?'}jeton=${c.api.token}`)} /></div>
    {/each}
  </div>
{/if}

<h3 class="sub">Partage sur Discord</h3>
<p class="muted small">Collez l'adresse d'un webhook (Paramètres du salon, Intégrations, Webhooks). Un bouton « Envoyer sur Discord » apparaît alors sur les clips. Rien n'est envoyé sans votre clic.</p>
<Row label="Adresse du webhook" vertical>
  <input class="field" class:bad={!webhookOk} bind:value={c.share.discordWebhookUrl} onchange={save} placeholder="https://discord.com/api/webhooks/…" spellcheck="false" />
  {#if !webhookOk}<span class="err">Cette adresse ne ressemble pas à un webhook Discord.</span>{/if}
</Row>

<style>
  .sub { margin: 32px 0 4px; font-size: 13px; }
  .sub.first { margin-top: 8px; }
  .small { font-size: 12px; line-height: 1.6; max-width: 640px; margin-bottom: 4px; }
  .field { height: 32px; padding: 0 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); outline: none; width: 100%; }
  .field:focus { border-color: var(--line-strong); }
  .field.bad { border-color: var(--rec); }
  .port { width: 110px; }
  code { font-family: var(--mono); font-size: 12px; }
  .tok { padding: 6px 10px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); user-select: all; }
  .examples { border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); margin: 4px 0 8px; }
  .ex { display: grid; grid-template-columns: 220px 1fr auto; align-items: center; gap: 12px; padding: 8px 8px 8px 14px; border-top: 1px solid var(--line); }
  .ex:first-child { border-top: 0; }
  .ex code { color: var(--text); user-select: all; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .err { color: var(--rec); font-size: 12px; }
</style>
