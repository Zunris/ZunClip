<script lang="ts">
  let { checked = $bindable(false), disabled = false, label = '', onchange }: { checked?: boolean; disabled?: boolean; label?: string; onchange?: (v: boolean) => void } = $props();
  function toggle() { if (disabled) return; checked = !checked; onchange?.(checked); }
</script>

<button type="button" role="switch" aria-checked={checked} aria-label={label} class="toggle" class:on={checked} {disabled} onclick={toggle}>
  <span class="knob"></span>
</button>

<style>
  .toggle { position: relative; width: 32px; height: 18px; border-radius: 9px; background: var(--line-strong); flex: none; transition: background var(--t) var(--ease); }
  .toggle.on { background: var(--accent); }
  .knob { position: absolute; top: 2px; left: 2px; width: 14px; height: 14px; border-radius: 50%; background: var(--text); transition: transform var(--t) var(--ease), background var(--t) var(--ease); }
  .on .knob { transform: translateX(14px); background: var(--accent-ink); }
  :global([data-theme='light']) .knob { background: #fff; }
  :global([data-theme='light']) .on .knob { background: #fff; }
  .toggle:disabled { opacity: 0.4; cursor: not-allowed; }
</style>
