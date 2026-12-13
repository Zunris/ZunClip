<script lang="ts">
  import type { Snippet } from 'svelte';
  import { LoaderCircle } from '@lucide/svelte';

  let {
    variant = 'secondary', size = 'md', disabled = false, busy = false, title = '', type = 'button', onclick, children, icon, ...rest
  }: {
    variant?: 'primary' | 'secondary' | 'ghost' | 'danger' | 'record'; size?: 'sm' | 'md' | 'lg'; disabled?: boolean; busy?: boolean;
    title?: string; type?: 'button' | 'submit'; onclick?: (e: MouseEvent) => void; children?: Snippet; icon?: any; [k: string]: any;
  } = $props();
</script>

<button {type} class="btn {variant} {size}" class:icon-only={!children} disabled={disabled || busy} {title} aria-label={title || undefined} aria-busy={busy} {onclick} {...rest}>
  {#if busy}
    <LoaderCircle size={size === 'sm' ? 14 : 16} class="spin" />
  {:else if icon}
    {@const Icon = icon}
    <Icon size={size === 'sm' ? 14 : 16} strokeWidth={1.75} />
  {/if}
  {#if children}<span>{@render children()}</span>{/if}
</button>

<style>
  .btn {
    display: inline-flex; align-items: center; justify-content: center; gap: 8px;
    height: 32px; padding: 0 12px; border-radius: var(--r); border: 1px solid transparent;
    font-weight: 500; white-space: nowrap; transition: background var(--t-fast) var(--ease), border-color var(--t-fast) var(--ease), color var(--t-fast) var(--ease), transform var(--t-fast) var(--ease);
  }
  .btn:active:not(:disabled) { transform: translateY(1px); }
  .sm { height: 28px; padding: 0 10px; font-size: 12px; gap: 6px; }
  .lg { height: 40px; padding: 0 18px; font-size: 14px; }
  .icon-only { width: 32px; padding: 0; }
  .icon-only.sm { width: 28px; }
  .icon-only.lg { width: 40px; }

  .primary { background: var(--accent); color: var(--accent-ink); }
  .primary:hover:not(:disabled) { background: var(--accent-hover); }
  .secondary { background: var(--raised); border-color: var(--line); color: var(--text); }
  .secondary:hover:not(:disabled) { background: var(--hover); border-color: var(--line-strong); }
  .ghost { color: var(--text-2); }
  .ghost:hover:not(:disabled) { background: var(--raised); color: var(--text); }
  .danger { background: var(--raised); border-color: var(--line); color: var(--rec); }
  .danger:hover:not(:disabled) { background: var(--rec-soft); border-color: color-mix(in srgb, var(--rec) 40%, transparent); }
  .record { background: var(--rec); color: #fff; }
  .record:hover:not(:disabled) { background: color-mix(in srgb, var(--rec) 88%, white); }
  .btn:disabled { opacity: 0.45; cursor: not-allowed; }
  :global(.spin) { animation: spin 0.9s linear infinite; }
  @keyframes spin { to { transform: rotate(360deg); } }
</style>
