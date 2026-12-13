<script lang="ts">
  // Bouton qui ouvre un menu (même rendu que le clic droit) juste en dessous de lui.
  import type { Snippet } from 'svelte';
  import ContextMenu, { type MenuItem } from './ContextMenu.svelte';
  import { ChevronDown } from '@lucide/svelte';

  let { items, children, label, title = '', chevron = true }: { items: () => MenuItem[]; children: Snippet; label: string; title?: string; chevron?: boolean } = $props();
  let btn: HTMLButtonElement;
  let menu = $state<{ x: number; y: number; items: MenuItem[] } | null>(null);
  function open() {
    const r = btn.getBoundingClientRect();
    menu = menu ? null : { x: r.left, y: r.bottom + 6, items: items() };
  }
</script>

<button bind:this={btn} class="mb" class:open={!!menu} onclick={open} aria-haspopup="menu" aria-expanded={!!menu} aria-label={label} {title}>
  {@render children()}
  {#if chevron}<ChevronDown size={15} strokeWidth={1.75} class="chev" />{/if}
</button>
{#if menu}<ContextMenu x={menu.x} y={menu.y} items={menu.items} onclose={() => (menu = null)} />{/if}

<style>
  .mb { display: flex; align-items: center; gap: 8px; height: 36px; padding: 0 10px; border-radius: var(--r); color: var(--text); font-weight: 500; white-space: nowrap; transition: background var(--t-fast) var(--ease); }
  .mb:hover, .mb.open { background: var(--raised); }
  .mb :global(.chev) { color: var(--text-3); transition: transform var(--t-fast) var(--ease); }
  .mb.open :global(.chev) { transform: rotate(180deg); }
</style>
