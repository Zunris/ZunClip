<script module lang="ts">
  export type Filters = { tags: string[]; games: string[]; kinds: string[]; favorites: boolean; trash: boolean };
</script>

<script lang="ts">
  // Panneau « Filtre » : sections dépliables (par étiquette, par jeu, par type), choix multiples.
  import { ChevronDown, ChevronUp, Check, Star, Trash2 } from '@lucide/svelte';
  import { fly, slide } from 'svelte/transition';

  let { value = $bindable(), games, tags, trashCount = 0 }: {
    value: Filters; games: { game: string; count: number }[]; tags: string[]; trashCount?: number;
  } = $props();

  let open = $state(false);
  let sections = $state<Record<string, boolean>>({ tags: false, games: true, kinds: true });
  let btn: HTMLButtonElement;
  let alignRight = $state(false);

  const kinds = [
    { value: 'clip', label: 'Clips' }, { value: 'enregistrement', label: 'Enregistrements' },
    { value: 'capture', label: "Captures d'écran" }, { value: 'export', label: 'Exports' }, { value: 'import', label: 'Importés' },
  ];
  const count = $derived(value.tags.length + value.games.length + value.kinds.length + (value.favorites ? 1 : 0) + (value.trash ? 1 : 0));

  function toggle(list: 'tags' | 'games' | 'kinds', v: string) {
    const cur = value[list];
    value = { ...value, [list]: cur.includes(v) ? cur.filter((x) => x !== v) : [...cur, v], trash: false };
  }
  function reset() { value = { tags: [], games: [], kinds: [], favorites: false, trash: false }; }
  function key(e: KeyboardEvent) { if (e.key === 'Escape') open = false; }
</script>

<svelte:window onkeydown={key} />

<div class="wrap">
  <button bind:this={btn} class="trigger" class:open class:active={count > 0} aria-expanded={open} aria-haspopup="dialog"
    onclick={() => { alignRight = btn.getBoundingClientRect().left + 320 > window.innerWidth; open = !open; }}>
    <span>Filtre</span>
    {#if count}<span class="badge num">{count}</span>{/if}
    {#if open}<ChevronUp size={14} strokeWidth={1.75} />{:else}<ChevronDown size={14} strokeWidth={1.75} />{/if}
  </button>

  {#if open}
    <div class="catcher" onpointerdown={() => (open = false)} role="presentation"></div>
    <div class="panel" class:right={alignRight} role="dialog" aria-label="Filtre" transition:fly={{ y: -4, duration: 140 }}>
      <div class="title">
        <span>Filtre</span>
        {#if count}<button class="reset" onclick={reset}>Réinitialiser</button>{/if}
      </div>

      <label class="quick">
        <span class="box" class:on={value.favorites}>{#if value.favorites}<Check size={12} strokeWidth={3} />{/if}</span>
        <input type="checkbox" checked={value.favorites} onchange={() => (value = { ...value, favorites: !value.favorites, trash: false })} />
        <Star size={14} strokeWidth={1.8} /> Favoris seulement
      </label>

      {#each [{ id: 'tags', label: 'Par étiquette' }, { id: 'games', label: 'Par jeu' }, { id: 'kinds', label: 'Par type' }] as sec}
        <div class="sec">
          <button class="sec-head" aria-expanded={sections[sec.id]} onclick={() => (sections[sec.id] = !sections[sec.id])}>
            <span>{sec.label}</span>
            {#if (sec.id === 'tags' && value.tags.length) || (sec.id === 'games' && value.games.length) || (sec.id === 'kinds' && value.kinds.length)}
              <span class="dot"></span>
            {/if}
            <span class="sp"></span>
            {#if sections[sec.id]}<ChevronUp size={16} />{:else}<ChevronDown size={16} />{/if}
          </button>
          {#if sections[sec.id]}
            <div class="opts" transition:slide={{ duration: 160 }}>
              {#if sec.id === 'tags'}
                {#each tags as t}
                  <label class="opt"><span class="box" class:on={value.tags.includes(t)}>{#if value.tags.includes(t)}<Check size={12} strokeWidth={3} />{/if}</span>
                    <input type="checkbox" checked={value.tags.includes(t)} onchange={() => toggle('tags', t)} />{t}</label>
                {:else}<p class="none">Aucune étiquette. Ajoute-en depuis la fiche d'un clip.</p>{/each}
              {:else if sec.id === 'games'}
                {#each games as g}
                  <label class="opt"><span class="box" class:on={value.games.includes(g.game)}>{#if value.games.includes(g.game)}<Check size={12} strokeWidth={3} />{/if}</span>
                    <input type="checkbox" checked={value.games.includes(g.game)} onchange={() => toggle('games', g.game)} />{g.game}<span class="n num">{g.count}</span></label>
                {:else}<p class="none">Aucun jeu pour l'instant.</p>{/each}
              {:else}
                {#each kinds as k}
                  <label class="opt"><span class="box" class:on={value.kinds.includes(k.value)}>{#if value.kinds.includes(k.value)}<Check size={12} strokeWidth={3} />{/if}</span>
                    <input type="checkbox" checked={value.kinds.includes(k.value)} onchange={() => toggle('kinds', k.value)} />{k.label}</label>
                {/each}
              {/if}
            </div>
          {/if}
        </div>
      {/each}

      <button class="trash" class:on={value.trash} onclick={() => { value = { tags: [], games: [], kinds: [], favorites: false, trash: !value.trash }; open = false; }}>
        <Trash2 size={14} strokeWidth={1.8} /> {value.trash ? 'Quitter la corbeille' : 'Voir la corbeille'}{#if trashCount && !value.trash}<span class="n num">{trashCount}</span>{/if}
      </button>
    </div>
  {/if}
</div>

<style>
  .wrap { position: relative; }
  .trigger { display: flex; align-items: center; gap: 8px; height: 34px; min-width: 120px; padding: 0 10px 0 12px; border-radius: var(--r); background: var(--bg); border: 1px solid var(--line); color: var(--text); font-weight: 500; justify-content: space-between; }
  .trigger:hover, .trigger.open { border-color: var(--line-strong); }
  .trigger.active { border-color: color-mix(in srgb, var(--accent) 45%, var(--line)); }
  .trigger :global(svg) { color: var(--text-2); }
  .badge { min-width: 18px; height: 18px; padding: 0 5px; border-radius: 9px; background: var(--accent); color: var(--accent-ink); font-size: 11px; display: grid; place-items: center; }
  .catcher { position: fixed; inset: 0; z-index: 60; }
  .panel { position: absolute; top: calc(100% + 6px); left: 0; z-index: 61; width: 300px; max-height: 70vh; overflow: auto; padding: 6px 0; background: var(--raised); border: 1px solid var(--line-strong); border-radius: var(--r-lg); box-shadow: 0 10px 28px rgba(0, 0, 0, 0.4); }
  .panel.right { left: auto; right: 0; }
  .title { display: flex; justify-content: space-between; align-items: center; padding: 10px 16px 8px; font-size: 15px; font-weight: 600; }
  .reset { font-size: 12px; font-weight: 500; color: var(--accent); }
  .quick { display: flex; align-items: center; gap: 10px; padding: 8px 16px; cursor: pointer; color: var(--text); }
  .quick :global(svg) { color: var(--text-2); }
  .sec { border-top: 1px solid var(--line); }
  .sec-head { width: 100%; display: flex; align-items: center; gap: 8px; height: 46px; padding: 0 16px; color: var(--text); text-align: left; }
  .sec-head:hover { background: var(--hover); }
  .sec-head :global(svg) { color: var(--text-2); }
  .dot { width: 6px; height: 6px; border-radius: 50%; background: var(--accent); }
  .sp { flex: 1; }
  .opts { padding: 0 8px 8px; display: flex; flex-direction: column; }
  .opt { display: flex; align-items: center; gap: 10px; height: 32px; padding: 0 8px; border-radius: var(--r-sm); cursor: pointer; }
  .opt:hover { background: var(--hover); }
  input { position: absolute; opacity: 0; pointer-events: none; width: 0; height: 0; }
  .box { width: 16px; height: 16px; border-radius: 4px; flex: none; display: grid; place-items: center; box-shadow: inset 0 0 0 1.5px var(--line-strong); color: var(--accent-ink); transition: background var(--t-fast); }
  .box.on { background: var(--accent); box-shadow: none; }
  .n { margin-left: auto; font-size: 11px; color: var(--text-3); }
  .none { font-size: 12px; color: var(--text-3); padding: 4px 8px 8px; }
  .trash { width: 100%; display: flex; align-items: center; gap: 10px; height: 42px; padding: 0 16px; border-top: 1px solid var(--line); color: var(--text-2); margin-top: 2px; }
  .trash:hover { background: var(--hover); color: var(--text); }
  .trash.on { color: var(--accent); }
</style>
