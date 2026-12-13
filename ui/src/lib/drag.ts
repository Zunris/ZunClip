// Glisser-déposer de vrais fichiers hors de ZunClip (Discord, Explorateur, navigateur…).
// Le glissement HTML d'une page ne peut pas transporter un fichier : dès que la souris bouge de quelques pixels
// bouton enfoncé, on demande à la fenêtre Windows de lancer elle-même le glisser-déposer du fichier.
import { call } from './bridge';
import { app } from './app.svelte';

export type DragSource = { ids?: number[]; fichiers?: string[] } | null;

/** Action Svelte : <div use:fileDrag={() => ({ ids: [m.id] })}>. */
export function fileDrag(node: HTMLElement, source: () => DragSource) {
  let start: { x: number; y: number } | null = null;
  let busy = false;

  function down(e: PointerEvent) {
    if (e.button !== 0) return;
    // Pas depuis un bouton ou un champ : ils gardent leur clic normal
    if ((e.target as HTMLElement).closest('button, input, select, textarea, a, [data-nodrag]')) return;
    start = { x: e.clientX, y: e.clientY };
  }
  function move(e: PointerEvent) {
    if (!start || busy || (e.buttons & 1) === 0) { if ((e.buttons & 1) === 0) start = null; return; }
    if (Math.hypot(e.clientX - start.x, e.clientY - start.y) < 6) return;
    const src = source();
    start = null;
    if (!src) return;
    busy = true;
    node.classList.add('dragging');
    call('fichier.glisser', src)
      .catch((err) => app.toast('error', err.message))
      .finally(() => { busy = false; node.classList.remove('dragging'); });
  }
  function up() { start = null; }
  // Empêche le glissement HTML des images (miniatures), qui ne transporterait pas le fichier
  function nativeDragStart(e: DragEvent) { e.preventDefault(); }

  node.addEventListener('pointerdown', down);
  node.addEventListener('pointermove', move);
  node.addEventListener('pointerup', up);
  node.addEventListener('dragstart', nativeDragStart);
  return {
    destroy() {
      node.removeEventListener('pointerdown', down);
      node.removeEventListener('pointermove', move);
      node.removeEventListener('pointerup', up);
      node.removeEventListener('dragstart', nativeDragStart);
    },
  };
}
