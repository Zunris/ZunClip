<script lang="ts">
  import { ChevronDown } from '@lucide/svelte';
  let { value = $bindable(), options, disabled = false, label = '', width = '', onchange }: {
    value: any; options: { value: any; label: string; disabled?: boolean }[]; disabled?: boolean; label?: string; width?: string; onchange?: (v: any) => void;
  } = $props();
</script>

<label class="select" style:width>
  <select bind:value {disabled} aria-label={label} onchange={() => onchange?.(value)}>
    {#each options as o (o.value)}
      <option value={o.value} disabled={o.disabled}>{o.label}</option>
    {/each}
  </select>
  <ChevronDown size={14} strokeWidth={1.75} class="chev" />
</label>

<style>
  .select { position: relative; display: inline-flex; min-width: 160px; }
  select {
    appearance: none; width: 100%; height: 32px; padding: 0 30px 0 10px; border-radius: var(--r);
    background: var(--raised); border: 1px solid var(--line); color: var(--text); cursor: pointer;
    transition: border-color var(--t-fast) var(--ease);
  }
  select:hover:not(:disabled) { border-color: var(--line-strong); }
  select:disabled { opacity: 0.45; cursor: not-allowed; }
  option { background: var(--surface); color: var(--text); }
  .select :global(.chev) { position: absolute; right: 10px; top: 9px; pointer-events: none; color: var(--text-2); }
</style>
