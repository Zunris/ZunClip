<script module lang="ts">
  // Menu contextuel (clic droit), au style de l'application : apparaît sous la souris, reste dans la fenêtre.
  export type MenuItem = { label: string; icon?: any; run: () => void; danger?: boolean; disabled?: boolean; separator?: false } | { separator: true };
</script>

<script lang="ts">
  let { x, y, items, onclose }: { x: number; y: number; items: MenuItem[]; onclose: () => void } = $props();
  let el: HTMLDivElement;
  let pos = $state({ left: x, top: y });
  $effect(() => {
    const r = el.getBoundingClientRect();
    pos = { left: Math.min(x, window.innerWidth - r.width - 8), top: Math.min(y, window.innerHeight - r.height - 8) };
    el.querySelector<HTMLButtonElement>('button')?.focus();
  });
  function key(e: KeyboardEvent) {
    if (e.key === 'Escape') onclose();
    const buttons = [...el.querySelectorAll<HTMLButtonElement>('button:not(:disabled)')];
    const i = buttons.indexOf(document.activeElement as HTMLButtonElement);
    if (e.key === 'ArrowDown') { e.preventDefault(); buttons[(i + 1) % buttons.length]?.focus(); }
    if (e.key === 'ArrowUp') { e.preventDefault(); buttons[(i - 1 + buttons.length) % buttons.length]?.focus(); }
  }
</script>

<svelte:window onkeydown={key} onblur={onclose} onresize={onclose} />
<div class="catcher" onpointerdown={onclose} oncontextmenu={(e) => { e.preventDefault(); onclose(); }} role="presentation"></div>
<div class="menu" bind:this={el} style:left="{pos.left}px" style:top="{pos.top}px" role="menu">
  {#each items as it}
    {#if it.separator}<div class="sep" role="separator"></div>
    {:else}
      {@const Icon = it.icon}
      <button role="menuitem" class:danger={it.danger} disabled={it.disabled} onclick={() => { onclose(); it.run(); }}>
        <span class="ic">{#if Icon}<Icon size={15} strokeWidth={1.7} />{/if}</span>{it.label}
      </button>
    {/if}
  {/each}
</div>

<style>
  .catcher { position: fixed; inset: 0; z-index: 70; }
  .menu { position: fixed; z-index: 71; min-width: 220px; padding: 4px; background: var(--raised); border: 1px solid var(--line-strong); border-radius: var(--r-lg); box-shadow: 0 8px 24px rgba(0, 0, 0, 0.35); animation: pop 120ms var(--ease); }
  @keyframes pop { from { opacity: 0; transform: scale(0.98); } }
  button { width: 100%; display: flex; align-items: center; gap: 10px; height: 30px; padding: 0 10px 0 8px; border-radius: var(--r-sm); text-align: left; color: var(--text); }
  button:hover, button:focus-visible { background: var(--hover); outline: none; }
  button:disabled { opacity: 0.4; }
  .ic { width: 16px; display: grid; place-items: center; color: var(--text-2); }
  .danger { color: var(--rec); }
  .danger .ic { color: var(--rec); }
  .sep { height: 1px; margin: 4px 6px; background: var(--line); }
</style>
