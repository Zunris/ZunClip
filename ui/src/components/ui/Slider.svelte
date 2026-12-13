<script lang="ts">
  let { value = $bindable(0), min = 0, max = 100, step = 1, disabled = false, label = '', format, onchange, oninput, width = '180px' }: {
    value?: number; min?: number; max?: number; step?: number; disabled?: boolean; label?: string;
    format?: (v: number) => string; onchange?: (v: number) => void; oninput?: (v: number) => void; width?: string;
  } = $props();
  const pct = $derived(((value - min) / (max - min)) * 100);
</script>

<div class="slider" style:width>
  <input type="range" bind:value {min} {max} {step} {disabled} aria-label={label} style:--p="{pct}%"
    oninput={() => oninput?.(value)} onchange={() => onchange?.(value)} />
  {#if format}<span class="val num">{format(value)}</span>{/if}
</div>

<style>
  .slider { display: inline-flex; align-items: center; gap: 10px; }
  input { flex: 1; appearance: none; height: 18px; background: transparent; cursor: pointer; margin: 0; }
  input::-webkit-slider-runnable-track {
    height: 4px; border-radius: 2px;
    background: linear-gradient(to right, var(--accent) 0 var(--p), var(--line-strong) var(--p) 100%);
  }
  input::-webkit-slider-thumb {
    appearance: none; width: 14px; height: 14px; margin-top: -5px; border-radius: 50%;
    background: var(--text); border: 0; transition: transform var(--t-fast) var(--ease);
  }
  input:hover::-webkit-slider-thumb { transform: scale(1.15); }
  input:disabled { opacity: 0.4; cursor: not-allowed; }
  .val { min-width: 52px; text-align: right; color: var(--text-2); font-size: 12px; }
</style>
