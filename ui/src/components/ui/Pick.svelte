<script lang="ts">
  // Sélecteur compact pour la barre de capture : la valeur affichée, un clic ouvre la liste sous le bouton.
  import { ChevronDown, Check } from '@lucide/svelte';
  import { fly } from 'svelte/transition';

  let { value, options, onchange, label, title = '', footer }: {
    value: any; options: { value: any; label: string; hint?: string }[]; onchange: (v: any) => void; label: string; title?: string;
    footer?: { label: string; run: () => void };
  } = $props();
  let open = $state(false);
  let alignRight = $state(false);
  let btn: HTMLButtonElement;
  const current = $derived(options.find((o) => o.value === value)?.label ?? String(value));
  function pick(v: any) { open = false; onchange(v); }
  function key(e: KeyboardEvent) { if (e.key === 'Escape') open = false; }
</script>

<svelte:window onkeydown={key} />

<div class="pick">
  <button bind:this={btn} class="val" class:open onclick={() => { alignRight = btn.getBoundingClientRect().left + 260 > window.innerWidth; open = !open; }} aria-haspopup="listbox" aria-expanded={open} aria-label={label} {title}>
    <span>{current}</span><ChevronDown size={14} strokeWidth={1.75} />
  </button>
  {#if open}
    <div class="catcher" onpointerdown={() => (open = false)} role="presentation"></div>
    <div class="list" class:right={alignRight} role="listbox" aria-label={label} transition:fly={{ y: -4, duration: 140 }}>
      <div class="head">{label}</div>
      {#each options as o (o.value)}
        <button role="option" aria-selected={o.value === value} class:on={o.value === value} onclick={() => pick(o.value)}>
          <span class="ck">{#if o.value === value}<Check size={14} strokeWidth={2} />{/if}</span>
          <span class="l">{o.label}</span>
          {#if o.hint}<span class="h">{o.hint}</span>{/if}
        </button>
      {/each}
      {#if footer}<div class="sep"></div><button class="foot" onclick={() => { open = false; footer.run(); }}>{footer.label}</button>{/if}
    </div>
  {/if}
</div>

<style>
  .pick { position: relative; height: 100%; display: flex; }
  .val { display: flex; align-items: center; gap: 6px; white-space: nowrap; height: 100%; padding: 0 10px; color: var(--text); font-weight: 500; font-variant-numeric: tabular-nums; border-radius: var(--r-sm); transition: background var(--t-fast) var(--ease); }
  .val :global(svg) { color: var(--text-3); transition: transform var(--t-fast) var(--ease); }
  .val:hover, .val.open { background: var(--raised); }
  .val.open :global(svg) { transform: rotate(180deg); }
  .catcher { position: fixed; inset: 0; z-index: 60; }
  .list { position: absolute; top: calc(100% + 6px); left: 0; z-index: 61; min-width: 200px; padding: 4px; background: var(--raised); border: 1px solid var(--line-strong); border-radius: var(--r-lg); box-shadow: 0 8px 24px rgba(0, 0, 0, 0.35); }
  .list.right { left: auto; right: 0; }
  .head { padding: 6px 10px 4px; font-size: 11px; color: var(--text-3); font-weight: 500; }
  .list button { width: 100%; display: flex; align-items: center; gap: 8px; height: 32px; padding: 0 10px 0 6px; border-radius: var(--r-sm); text-align: left; }
  .list button:hover { background: var(--hover); }
  .ck { width: 16px; display: grid; place-items: center; color: var(--accent); }
  .l { flex: 1; white-space: nowrap; }
  .h { font-size: 11px; color: var(--text-3); white-space: nowrap; }
  .sep { height: 1px; margin: 4px 6px; background: var(--line); }
  .foot { color: var(--text-2); padding-left: 30px !important; }
</style>
