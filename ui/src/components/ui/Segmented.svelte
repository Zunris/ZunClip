<script lang="ts">
  let { value = $bindable(), options, label = '', onchange, size = 'md' }: {
    value: any; options: { value: any; label: string; title?: string }[]; label?: string; onchange?: (v: any) => void; size?: 'sm' | 'md';
  } = $props();
</script>

<div class="seg {size}" role="radiogroup" aria-label={label}>
  {#each options as o (o.value)}
    <button type="button" role="radio" aria-checked={value === o.value} class:on={value === o.value} title={o.title}
      onclick={() => { value = o.value; onchange?.(o.value); }}>{o.label}</button>
  {/each}
</div>

<style>
  .seg { display: inline-flex; padding: 2px; gap: 2px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); }
  button { height: 26px; padding: 0 12px; border-radius: var(--r-sm); color: var(--text-2); font-weight: 500; transition: background var(--t-fast) var(--ease), color var(--t-fast) var(--ease); }
  .sm button { height: 22px; padding: 0 8px; font-size: 12px; }
  button:hover { color: var(--text); }
  button.on { background: var(--raised); color: var(--text); box-shadow: inset 0 0 0 1px var(--line-strong); }
</style>
