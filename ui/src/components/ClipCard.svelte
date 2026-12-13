<script lang="ts">
  // Carte d'un clip : miniature (aperçu animé au survol, durée, favori), titre, ligne d'infos avec l'icône du jeu,
  // et une ligne d'actions (copier pour Discord, exporter, menu ⋮). En vue liste : une ligne compacte.
  import type { Media } from '../lib/types';
  import { duration, bytes, time, relative } from '../lib/format';
  import { fileDrag } from '../lib/drag';
  import { Star, Copy, EllipsisVertical, Image as ImageIcon, Circle, Upload, Monitor, Check } from '@lucide/svelte';

  let { m, icon = null, selected = false, list = false, onopen, onselect, onedit, onmenu, onshare, onfavorite, onexport }: {
    m: Media; icon?: string | null; selected?: boolean; list?: boolean; onopen: () => void; onselect: (e: MouseEvent) => void; onedit: () => void;
    onmenu: (e: MouseEvent) => void; onshare: () => void; onfavorite: () => void; onexport: () => void;
  } = $props();

  let hover = $state(false), playing = $state(false), imgOk = $state(true), iconOk = $state(true), copied = $state(false);
  let video: HTMLVideoElement | undefined = $state();
  let timer = 0;
  function enter() { hover = true; if (m.url && m.kind !== 'capture') timer = window.setTimeout(() => (playing = true), 350); }
  function leave() { hover = false; playing = false; clearTimeout(timer); }
  $effect(() => { if (playing && video) { video.currentTime = Math.min(m.duration * 0.2, Math.max(0, m.duration - 4)); video.play().catch(() => {}); } });

  const dateFmt = new Intl.DateTimeFormat('fr-FR', { day: 'numeric', month: 'short', year: 'numeric' });
  const title = $derived(m.title || `${m.kind === 'capture' ? 'Capture' : m.kind === 'enregistrement' ? 'Enregistrement' : m.kind === 'export' ? 'Export' : 'Clip'} de ${time(m.created)}`);
  const stop = (e: Event) => e.stopPropagation();
  function share(e: MouseEvent) { stop(e); onshare(); copied = true; setTimeout(() => (copied = false), 1600); }
</script>

<div class="card" class:list class:selected role="button" use:fileDrag={() => ({ ids: [m.id] })} title="Clic pour ouvrir, glisser pour déposer le fichier dans Discord ou un dossier" tabindex="0" aria-label="{title}, {m.game}" aria-pressed={selected}
  onmouseenter={enter} onmouseleave={leave}
  onclick={(e) => (e.ctrlKey || e.shiftKey ? onselect(e) : onopen())}
  ondblclick={() => m.kind !== 'capture' && onedit()}
  oncontextmenu={(e) => { e.preventDefault(); onmenu(e); }}
  onkeydown={(e) => { if (e.key === 'Enter') onopen(); if (e.key === ' ') { e.preventDefault(); onselect(e as any); } }}>
  <div class="thumb">
    {#if m.thumb && imgOk}
      <img src={m.thumb} alt="" loading="lazy" decoding="async" onerror={() => (imgOk = false)} />
    {:else if !m.probed}
      <div class="skeleton fill"></div>
    {:else}
      <div class="ph"><ImageIcon size={24} strokeWidth={1.5} /></div>
    {/if}
    {#if playing}<video bind:this={video} src={m.url} muted playsinline preload="none" class="preview"></video>{/if}

    <button class="check" class:visible={selected || hover} aria-label={selected ? 'Désélectionner' : 'Sélectionner'} onclick={(e) => { stop(e); onselect(e); }}>
      {#if selected}<svg viewBox="0 0 16 16" width="12" height="12"><path d="M3.5 8.5l3 3 6-7" fill="none" stroke="currentColor" stroke-width="2" /></svg>{/if}
    </button>
    <button class="star" class:on={m.favorite} class:visible={m.favorite || hover} aria-label={m.favorite ? 'Retirer des favoris' : 'Ajouter aux favoris'}
      onclick={(e) => { stop(e); onfavorite(); }}>
      <Star size={15} strokeWidth={1.8} fill={m.favorite ? 'currentColor' : 'none'} />
    </button>
    {#if m.kind === 'enregistrement'}<span class="chip"><Circle size={8} fill="var(--rec)" strokeWidth={0} /> Enregistrement</span>{/if}
    {#if m.kind !== 'capture' && m.duration > 0}<span class="dur num">{duration(m.duration)}</span>{/if}
  </div>

  <div class="body">
    <div class="title" title={title}>{title}</div>
    <div class="meta" title="{m.game}, {relative(m.created)}">
      <span class="gw" title={m.game}>{#if icon && iconOk}<img class="gi" src={icon} alt={m.game} onerror={() => (iconOk = false)} />{:else}<span class="gi letter">{m.game.charAt(0)}</span>{/if}</span>
      <span class="sep"></span>
      <Monitor size={13} strokeWidth={1.8} /><span>Sur le PC</span>
      <span class="sep"></span>
      <span class="num">{bytes(m.size)}</span>
      <span class="sep"></span>
      <span>{dateFmt.format(new Date(m.created))}</span>
    </div>
  </div>
  <div class="foot">
    <button class="link" onclick={share} title="Copie le fichier : colle-le directement dans Discord (Ctrl+V)">
      {#if copied}<Check size={16} strokeWidth={2} /> Copié{:else}<Copy size={16} strokeWidth={1.8} /> Copier le clip{/if}
    </button>
    <span class="grow"></span>
    {#if m.kind !== 'capture'}<button class="act" title="Exporter / compresser" aria-label="Exporter" onclick={(e) => { stop(e); onexport(); }}><Upload size={17} strokeWidth={1.8} /></button>{/if}
    <button class="act" title="Plus d'actions" aria-label="Plus d'actions" onclick={(e) => { stop(e); onmenu(e); }}><EllipsisVertical size={17} strokeWidth={1.8} /></button>
  </div>
</div>

<style>
  .card { display: flex; flex-direction: column; border-radius: 10px; background: var(--raised); overflow: hidden; cursor: pointer; outline-offset: 2px; transition: background var(--t-fast) var(--ease), box-shadow var(--t-fast) var(--ease); }
  .card:hover { background: var(--hover); }
  .card.selected { box-shadow: 0 0 0 2px var(--accent); }
  .thumb { position: relative; aspect-ratio: 16 / 9; background: var(--bg); overflow: hidden; }
  .thumb img, .preview { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; }
  .thumb img { transition: transform 500ms var(--ease); }
  .card:hover .thumb img { transform: scale(1.02); }
  .fill { position: absolute; inset: 0; border-radius: 0; }
  .ph { position: absolute; inset: 0; display: grid; place-items: center; color: var(--text-3); }
  .dur { position: absolute; bottom: 10px; right: 10px; height: 28px; padding: 0 9px; display: grid; place-items: center; border-radius: var(--r); background: rgba(8, 9, 11, 0.82); color: #fff; font-size: 13px; font-weight: 500; }
  .chip { position: absolute; left: 10px; bottom: 10px; display: inline-flex; align-items: center; gap: 5px; height: 24px; padding: 0 8px; border-radius: var(--r); background: rgba(8, 9, 11, 0.82); color: #eceef1; font-size: 11px; font-weight: 500; }
  .check { position: absolute; top: 10px; left: 10px; width: 22px; height: 22px; border-radius: 50%; display: grid; place-items: center; background: rgba(8, 9, 11, 0.55); box-shadow: inset 0 0 0 1.5px rgba(255, 255, 255, 0.8); color: var(--accent-ink); opacity: 0; transition: opacity var(--t-fast); }
  .check.visible { opacity: 1; }
  .selected .check { background: var(--accent); box-shadow: none; }
  .star { position: absolute; right: 10px; top: 10px; width: 30px; height: 30px; border-radius: 50%; display: grid; place-items: center; background: rgba(8, 9, 11, 0.7); color: #eceef1; opacity: 0; transition: opacity var(--t-fast), color var(--t-fast); }
  .star.visible { opacity: 1; }
  .star.on, .star:hover { color: var(--accent); }
  .body { padding: 12px 16px 10px; display: flex; flex-direction: column; gap: 6px; min-width: 0; }
  .title { font-size: 15px; font-weight: 700; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
  .meta { display: flex; align-items: center; gap: 6px; font-size: 12.5px; color: var(--text-2); white-space: nowrap; overflow: hidden; }
  .meta :global(svg) { color: var(--text-3); flex: none; }
  .gi { width: 16px; height: 16px; border-radius: 3px; object-fit: contain; flex: none; }
  .gi.letter { display: grid; place-items: center; background: var(--line-strong); font-size: 10px; font-weight: 700; color: var(--text); }
  .game { overflow: hidden; text-overflow: ellipsis; max-width: 120px; }
  .sep { width: 3px; height: 3px; border-radius: 50%; background: var(--text-3); flex: none; }
  .foot { display: flex; align-items: center; gap: 2px; padding: 4px 6px 6px 8px; border-top: 1px solid var(--line); margin-top: auto; }
  .link { display: flex; align-items: center; gap: 8px; height: 36px; padding: 0 10px; border-radius: var(--r); font-weight: 600; color: var(--text); }
  .link:hover { background: var(--line); }
  .grow { flex: 1; }
  .act { width: 36px; height: 36px; display: grid; place-items: center; border-radius: var(--r); color: var(--text-2); }
  .act:hover { background: var(--line); color: var(--text); }

  /* Vue liste */
  .card.list { display: grid; grid-template-columns: 176px 1fr auto; align-items: center; }
  .list .thumb { grid-row: span 1; }
  .list .dur { bottom: 6px; right: 6px; height: 20px; font-size: 11px; padding: 0 6px; }
  .list .star, .list .chip { display: none; }
  .list .foot { border-top: 0; margin: 0; padding-right: 8px; }
</style>
