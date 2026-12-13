<script lang="ts">
  import type { Snippet } from 'svelte';
  import { X } from '@lucide/svelte';
  import { fade, fly } from 'svelte/transition';
  import { cubicOut } from 'svelte/easing';

  let { title, onclose, children, footer, width = '560px', side = false }: {
    title: string; onclose: () => void; children: Snippet; footer?: Snippet; width?: string; side?: boolean;
  } = $props();

  function key(e: KeyboardEvent) { if (e.key === 'Escape') { e.stopPropagation(); onclose(); } }
  let panel: HTMLElement;
  $effect(() => { panel?.focus(); });
</script>

<svelte:window onkeydown={key} />

<div class="scrim" transition:fade={{ duration: 150 }} onclick={onclose} role="presentation"></div>
<div class="panel" class:side style:width bind:this={panel} tabindex="-1" role="dialog" aria-modal="true" aria-label={title}
  transition:fly={side ? { x: 24, duration: 200, easing: cubicOut } : { y: 8, duration: 180, easing: cubicOut }}>
  <header>
    <h2>{title}</h2>
    <button class="close" onclick={onclose} aria-label="Fermer"><X size={16} strokeWidth={1.75} /></button>
  </header>
  <div class="body">{@render children()}</div>
  {#if footer}<footer>{@render footer()}</footer>{/if}
</div>

<style>
  .scrim { position: fixed; inset: 0; background: var(--scrim); z-index: 40; }
  .panel {
    position: fixed; z-index: 41; left: 50%; top: 50%; transform: translate(-50%, -50%);
    max-width: calc(100vw - 48px); max-height: calc(100vh - 64px); display: flex; flex-direction: column;
    background: var(--surface); border: 1px solid var(--line-strong); border-radius: var(--r-lg); outline: none;
  }
  .panel.side { left: auto; right: 0; top: 0; bottom: 0; transform: none; max-height: none; height: 100vh; border-radius: 0; border-width: 0 0 0 1px; }
  header { display: flex; align-items: center; justify-content: space-between; padding: 16px 20px; border-bottom: 1px solid var(--line); }
  .close { width: 28px; height: 28px; border-radius: var(--r); display: grid; place-items: center; color: var(--text-2); }
  .close:hover { background: var(--raised); color: var(--text); }
  .body { padding: 20px; overflow: auto; flex: 1; }
  footer { display: flex; justify-content: flex-end; align-items: center; gap: 8px; padding: 14px 20px; border-top: 1px solid var(--line); }
</style>
