<script lang="ts">
  import { app } from '../lib/app.svelte';
  import { fly } from 'svelte/transition';
  import { cubicOut } from 'svelte/easing';
  import { CircleCheck, TriangleAlert, Info, X } from '@lucide/svelte';
  import { on } from '../lib/bridge';

  on('notification', (n) => app.toast('success', n.detail ? `${n.title} (${n.detail})` : n.title));
</script>

<div class="toasts" class:raised={app.screen === 'reglages'}
  class:above-card={!!app.doneExport} aria-live="polite">
  {#each app.toasts as t (t.id)}
    <div class="toast {t.kind}" in:fly={{ y: 8, duration: 180, easing: cubicOut }} out:fly={{ y: 4, duration: 150 }}>
      {#if t.kind === 'success'}<CircleCheck size={16} strokeWidth={1.75} class="ic" />
      {:else if t.kind === 'error' || t.kind === 'warning'}<TriangleAlert size={16} strokeWidth={1.75} class="ic" />
      {:else}<Info size={16} strokeWidth={1.75} class="ic" />{/if}
      <span class="text">{t.text}</span>
      {#if t.action}<button class="act" onclick={() => { t.action!.run(); app.dismiss(t.id); }}>{t.action.label}</button>{/if}
      <button class="x" onclick={() => app.dismiss(t.id)} aria-label="Fermer"><X size={14} /></button>
    </div>
  {/each}
</div>

<style>
  .toasts { position: fixed; right: 16px; bottom: 16px; display: flex; flex-direction: column; gap: 8px; z-index: 60; width: 380px; pointer-events: none; }
  .toasts.raised { bottom: 84px; }
  .toasts.above-card { bottom: 230px; } /* au-dessus de la carte « Export terminé » */ /* au-dessus de la barre « Enregistrer » */
  .toast {
    pointer-events: auto; display: flex; align-items: flex-start; gap: 10px; padding: 10px 10px 10px 12px;
    background: var(--raised); border: 1px solid var(--line-strong); border-radius: var(--r-lg); line-height: 1.4;
  }
  .toast :global(.ic) { flex: none; margin-top: 1px; }
  .success :global(.ic) { color: var(--accent); }
  .warning :global(.ic) { color: var(--warn); }
  .error :global(.ic) { color: var(--rec); }
  .info :global(.ic) { color: var(--text-2); }
  .text { flex: 1; }
  .act { color: var(--accent); font-weight: 500; padding: 0 4px; }
  .x { color: var(--text-3); width: 20px; height: 20px; display: grid; place-items: center; border-radius: var(--r-sm); }
  .x:hover { color: var(--text); background: var(--hover); }
</style>
