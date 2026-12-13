<script lang="ts">
  let { keys }: { keys: string } = $props();
  const parts = $derived(keys ? keys.split('+').map((k) => k.replace('Mouse4', 'Souris 4').replace('Mouse5', 'Souris 5').replace('Pad:', 'Manette ')) : []);
</script>

<span class="kbd">
  {#each parts as p, i}
    {#if i > 0}<span class="plus">+</span>{/if}<kbd>{p}</kbd>
  {:else}<span class="none">Aucun</span>{/each}
</span>

<style>
  .kbd { display: inline-flex; align-items: center; gap: 4px; }
  kbd {
    font-family: var(--font); font-size: 12px; font-weight: 500; min-width: 22px; height: 22px; padding: 0 6px;
    display: inline-grid; place-items: center; border-radius: var(--r-sm); background: var(--raised); border: 1px solid var(--line-strong); border-bottom-width: 2px; color: var(--text);
  }
  .plus { color: var(--text-3); font-size: 11px; }
  .none { color: var(--text-3); }
</style>
