// État de l'éditeur : projet non destructif, historique illimité (annuler / rétablir), sauvegarde automatique,
// et conversion entre le temps du montage (après découpe et vitesse) et le temps de la source.
import { call } from './bridge';
import type { Media, Project, Segment } from './types';

export const segDuration = (s: Segment) => {
  const a = clampSpeed(s.speed), b = clampSpeed(s.speedEnd ?? s.speed), d = Math.max(0, s.out - s.in);
  return Math.abs(a - b) < 1e-6 ? d / a : (d * Math.log(b / a)) / (b - a);
};
export const clampSpeed = (v: number) => Math.min(8, Math.max(0.1, v || 1));

export type Selection = { kind: 'segment' | 'text' | 'blur' | 'zoom' | 'caption'; index: number } | null;

export class EditorState {
  project = $state<Project>(null as any);
  media = $state<Media>(null as any);
  time = $state(0);                 // position sur la ligne de temps du montage (s)
  playing = $state(false);
  selection = $state<Selection>(null);
  zoom = $state(1);                 // pixels par seconde = base × zoom
  saved = $state<'ok' | 'saving' | 'dirty'>('ok');
  tab = $state<'audio' | 'texte' | 'effets' | 'vertical' | 'sous-titres'>('audio');
  waveforms = $state<Record<number, number[]>>({});
  filmstrip = $state<{ url: string; count: number } | null>(null);

  private undoStack: string[] = [];
  private redoStack: string[] = [];
  private saveTimer = 0;
  private lastSnapshot = '';

  get duration() { return this.project.segments.reduce((a, s) => a + segDuration(s), 0); }
  get fps() { return this.media?.fps || 60; }
  get canUndo() { return this.undoStack.length > 0; }
  get canRedo() { return this.redoStack.length > 0; }
  undoCount = $state(0);

  async load(m: Media) {
    const r = await call<{ project: Project; media: Media; saved: boolean }>('projet.charger', { id: m.id });
    this.media = r.media;
    this.project = r.project;
    this.lastSnapshot = JSON.stringify(r.project);
    // Formes d'onde et vignettes en arrière-plan
    r.media.audio.forEach((_, i) => {
      call<number[]>('projet.forme-onde', { id: m.id, piste: i, points: Math.min(6000, Math.max(400, Math.round(r.media.duration * 40))) })
        .then((w) => (this.waveforms = { ...this.waveforms, [i]: w })).catch(() => {});
    });
    call<{ url: string; count: number } | null>('projet.vignettes', { id: m.id, nombre: Math.min(60, Math.max(8, Math.round(r.media.duration / 2))) })
      .then((f) => (this.filmstrip = f)).catch(() => {});
  }

  /** Toute modification passe par ici : elle est mémorisée pour « annuler », puis sauvegardée. */
  change(fn: (p: Project) => void, coalesceKey?: string) {
    const before = JSON.stringify($state.snapshot(this.project));
    fn(this.project);
    const after = JSON.stringify($state.snapshot(this.project));
    if (after === before) return;
    // Les réglages continus (curseurs) ne créent qu'une étape d'historique par geste.
    if (!(coalesceKey && coalesceKey === this.lastKey && Date.now() - this.lastKeyAt < 800)) {
      this.undoStack.push(before);
      this.redoStack = [];
    }
    this.lastKey = coalesceKey; this.lastKeyAt = Date.now();
    this.undoCount = this.undoStack.length;
    this.scheduleSave();
  }
  private lastKey: string | undefined;
  private lastKeyAt = 0;

  undo() {
    const prev = this.undoStack.pop();
    if (!prev) return;
    this.redoStack.push(JSON.stringify($state.snapshot(this.project)));
    this.project = JSON.parse(prev);
    this.selection = null;
    this.undoCount = this.undoStack.length;
    this.scheduleSave();
  }
  redo() {
    const next = this.redoStack.pop();
    if (!next) return;
    this.undoStack.push(JSON.stringify($state.snapshot(this.project)));
    this.project = JSON.parse(next);
    this.undoCount = this.undoStack.length;
    this.scheduleSave();
  }

  private scheduleSave() {
    this.saved = 'dirty';
    clearTimeout(this.saveTimer);
    this.saveTimer = window.setTimeout(() => this.saveNow(), 700);
  }
  async saveNow() {
    const snap = JSON.stringify($state.snapshot(this.project));
    if (snap === this.lastSnapshot) { this.saved = 'ok'; return; }
    this.saved = 'saving';
    try {
      await call('projet.enregistrer', { projet: JSON.parse(snap) });
      this.lastSnapshot = snap;
      this.saved = 'ok';
    } catch { this.saved = 'dirty'; }
  }

  // ── Temps ──

  /** Segment et temps source correspondant à un temps du montage. */
  locate(t: number): { index: number; source: number; offset: number } {
    let acc = 0;
    const segs = this.project.segments;
    for (let i = 0; i < segs.length; i++) {
      const d = segDuration(segs[i]);
      if (t < acc + d || i === segs.length - 1) {
        const local = Math.max(0, Math.min(d, t - acc));
        return { index: i, source: this.localToSource(segs[i], local), offset: acc };
      }
      acc += d;
    }
    return { index: 0, source: segs[0]?.in ?? 0, offset: 0 };
  }

  /** Temps source → temps dans le segment (inverse de la rampe de vitesse). */
  localToSource(s: Segment, local: number): number {
    const a = clampSpeed(s.speed), b = clampSpeed(s.speedEnd ?? s.speed), D = s.out - s.in;
    if (Math.abs(a - b) < 1e-6 || D <= 0) return s.in + local * a;
    // v(x) = a + (b-a) x/D ; t(x) = D/(b-a) ln(v(x)/a)  →  x = D/(b-a) (a e^{t(b-a)/D} - a)
    const k = (b - a) / D;
    return s.in + (a * Math.exp(local * k) - a) / k;
  }

  segmentStart(i: number) { return this.project.segments.slice(0, i).reduce((a, s) => a + segDuration(s), 0); }

  speedAt(t: number) {
    const { index, source } = this.locate(t);
    const s = this.project.segments[index];
    if (!s) return 1;
    const a = clampSpeed(s.speed), b = clampSpeed(s.speedEnd ?? s.speed);
    return a + (b - a) * ((source - s.in) / Math.max(1e-6, s.out - s.in));
  }

  // ── Opérations de montage ──

  split(t = this.time) {
    const { index, source } = this.locate(t);
    const s = this.project.segments[index];
    if (!s || source - s.in < 0.05 || s.out - source < 0.05) return false;
    this.change((p) => {
      const seg = p.segments[index];
      const second: Segment = { ...seg, in: source };
      seg.out = source;
      if (seg.speedEnd != null) {
        const mid = seg.speed + (seg.speedEnd - seg.speed) * ((source - seg.in) / (second.out - seg.in));
        second.speed = mid; seg.speedEnd = mid;
      }
      p.segments.splice(index + 1, 0, second);
    });
    this.selection = { kind: 'segment', index: index + 1 };
    return true;
  }

  removeSegment(i: number) {
    if (this.project.segments.length <= 1) return false;
    this.change((p) => p.segments.splice(i, 1));
    this.selection = null;
    this.time = Math.min(this.time, this.duration);
    return true;
  }

  /** Garde [début, fin] du montage (repères I / O) : découpe et retire le reste. */
  trimTo(start: number, end: number) {
    if (end - start < 0.1) return;
    this.split(end);
    this.split(start);
    this.change((p) => {
      let acc = 0;
      p.segments = p.segments.filter((s) => {
        const d = segDuration(s), mid = acc + d / 2;
        acc += d;
        return mid > start && mid < end;
      });
    });
    this.time = 0;
    this.selection = null;
  }
}
