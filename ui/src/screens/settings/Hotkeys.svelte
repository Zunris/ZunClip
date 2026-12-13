<script lang="ts">
  import { app } from '../../lib/app.svelte';
  import { call } from '../../lib/bridge';
  import type { Hotkey, HotkeyAction } from '../../lib/types';
  import Toggle from '../../components/ui/Toggle.svelte';
  import Button from '../../components/ui/Button.svelte';
  import Kbd from '../../components/ui/Kbd.svelte';
  import Select from '../../components/ui/Select.svelte';
  import { Plus, Trash2, TriangleAlert } from '@lucide/svelte';

  const c = $derived(app.config);
  const save = () => app.markDirty();
  let capturing = $state<number | null>(null);

  const labels: Record<HotkeyAction, string> = {
    saveClip: 'Sauvegarder un clip', toggleRecording: 'Démarrer ou arrêter l\'enregistrement', screenshot: 'Capture d\'écran',
    marker: 'Poser un marqueur', toggleMic: 'Couper ou réactiver le micro', toggleBuffer: 'Activer ou désactiver le buffer',
    toggleDesktopCapture: "Mode capture bureau (tout l'écran ou le jeu)",
  };
  const human = (s: number) => (s < 60 ? `${s} s` : `${s / 60} min`);

  async function capture(i: number) {
    capturing = i;
    const k = await call<string | null>('raccourci.capturer');
    capturing = null;
    if (!k) return;
    const dupe = c.hotkeys.findIndex((h, j) => j !== i && h.enabled && h.keys === k);
    if (dupe >= 0) { app.toast('warning', `${k} est déjà utilisé pour « ${labels[c.hotkeys[dupe].action].toLowerCase()} ».`); return; }
    c.hotkeys[i].keys = k;
    c.hotkeys[i].enabled = true;
    save();
  }
  function addClipKey() {
    const used = new Set(c.hotkeys.filter((h) => h.action === 'saveClip').map((h) => h.seconds));
    const s = [60, 120, 300, 15].find((x) => !used.has(x)) ?? 60;
    c.hotkeys = [...c.hotkeys, { action: 'saveClip', keys: '', seconds: s, enabled: true }];
    capture(c.hotkeys.length - 1);
  }
  const conflicts = $derived(app.state?.conflicts ?? []);
</script>

<p class="lead muted">Les raccourcis fonctionnent en jeu, même en plein écran. Boutons de souris (4 et 5) et manettes Xbox ou PlayStation acceptés : cliquez sur un raccourci puis appuyez sur la combinaison voulue.</p>

{#if conflicts.length}
  <div class="conflicts" role="alert">
    <TriangleAlert size={16} strokeWidth={1.75} />
    <div>{#each conflicts as cf}<p>{cf}</p>{/each}</div>
  </div>
{/if}

<div class="list">
  {#each c.hotkeys as h, i}
    <div class="hk" class:off={!h.enabled}>
      <div class="what">
        <span class="label">{labels[h.action]}</span>
        {#if h.action === 'saveClip'}
          <Select value={h.seconds} width="190px" label="Durée" onchange={(v) => { h.seconds = Number(v); save(); }} options={[
            { value: 0, label: `Durée par défaut (${c.buffer.defaultClipSeconds ? human(c.buffer.defaultClipSeconds) : 'tout le buffer'})` },
            ...[15, 30, 60, 120, 300, 600].map((s) => ({ value: s, label: `${human(s)} précises` }))]} />
        {/if}
      </div>
      <button class="keys" class:capturing={capturing === i} onclick={() => capture(i)} aria-label="Modifier le raccourci">
        {#if capturing === i}<span class="wait">Appuyez sur une combinaison…</span>{:else}<Kbd keys={h.keys} />{/if}
      </button>
      <Toggle bind:checked={h.enabled} onchange={save} label="Activer" />
      {#if c.hotkeys.filter((x) => x.action === h.action).length > 1}
        <Button size="sm" variant="ghost" icon={Trash2} title="Supprimer" onclick={() => { c.hotkeys = c.hotkeys.filter((_, j) => j !== i); save(); }} />
      {:else}<span class="ph"></span>{/if}
    </div>
  {/each}
</div>
<div class="more">
  <Button size="sm" icon={Plus} onclick={addClipKey}>Ajouter un raccourci de clip d'une autre durée</Button>
</div>

<h3 class="sub">Depuis un autre programme</h3>
<p class="muted small">Stream Deck, AutoHotkey ou un raccourci du bureau peuvent lancer <code>zunclip-cli save 30</code>, ou utiliser l'API locale (Paramètres, Intégrations).</p>

<style>
  .lead { margin-bottom: 20px; line-height: 1.6; max-width: 640px; }
  .conflicts { display: flex; gap: 10px; padding: 12px 14px; border-radius: var(--r-lg); background: var(--warn-soft); border: 1px solid color-mix(in srgb, var(--warn) 35%, transparent); color: var(--warn); margin-bottom: 16px; }
  .conflicts p { color: var(--text); line-height: 1.5; }
  .list { border: 1px solid var(--line); border-radius: var(--r-lg); background: var(--surface); }
  .hk { display: grid; grid-template-columns: 1fr 230px auto 28px; align-items: center; gap: 16px; padding: 10px 14px; border-top: 1px solid var(--line); min-height: 56px; }
  .hk:first-child { border-top: 0; }
  .hk.off .label, .hk.off .keys { opacity: 0.5; }
  .what { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
  .label { font-weight: 500; }
  .keys { height: 34px; display: flex; align-items: center; justify-content: flex-start; padding: 0 8px; border-radius: var(--r); border: 1px solid var(--line); background: var(--bg); transition: border-color var(--t-fast) var(--ease); }
  .keys:hover { border-color: var(--line-strong); }
  .keys.capturing { border-color: var(--accent); }
  .wait { color: var(--accent); font-size: 12px; }
  .ph { width: 28px; }
  .more { margin-top: 12px; }
  .sub { margin: 32px 0 8px; font-size: 13px; }
  .small { font-size: 12px; line-height: 1.6; }
  code { font-family: var(--mono); font-size: 12px; padding: 1px 5px; border-radius: var(--r-sm); background: var(--raised); color: var(--text); }
</style>
