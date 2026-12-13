<script lang="ts">
  import type { Snippet } from 'svelte';
  // Ligne de réglage : libellé et explication à gauche, contrôle à droite.
  let { label, hint = '', children, disabled = false, vertical = false }: { label: string; hint?: string; children: Snippet; disabled?: boolean; vertical?: boolean } = $props();
</script>

<div class="row" class:disabled class:vertical>
  <div class="text">
    <div class="label">{label}</div>
    {#if hint}<div class="hint">{hint}</div>{/if}
  </div>
  <div class="control">{@render children()}</div>
</div>

<style>
  .row { display: flex; align-items: center; justify-content: space-between; gap: 24px; padding: 14px 0; border-top: 1px solid var(--line); min-height: 60px; }
  .row:first-child { border-top: 0; }
  .vertical { flex-direction: column; align-items: stretch; gap: 12px; }
  .text { min-width: 0; max-width: 520px; }
  .label { font-weight: 500; }
  .hint { color: var(--text-2); font-size: 12px; margin-top: 2px; line-height: 1.5; }
  .control { display: flex; align-items: center; gap: 8px; flex: none; }
  .vertical .control { flex: 1; }
  .disabled .text { opacity: 0.5; }
</style>
