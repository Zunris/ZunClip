// État global de l'interface (runes Svelte 5).
import { call, on } from './bridge';
import type { AppState, Config, Job, Stats, Media, UpdateState } from './types';

export type Screen = 'bibliotheque' | 'editeur' | 'reglages';
export type Toast = { id: number; kind: 'info' | 'success' | 'warning' | 'error' | 'update'; text: string; action?: { label: string; run: () => void } };

class App {
  ready = $state(false);
  loadError = $state<string | null>(null);
  state = $state<AppState | null>(null);
  stats = $state<Stats | null>(null);
  jobs = $state<Job[]>([]);
  screen = $state<Screen>('bibliotheque');
  editing = $state<Media | null>(null);
  settingsSection = $state('capture');
  toasts = $state<Toast[]>([]);
  exportFor = $state<{ media: Media; project?: any } | null>(null);
  queueOpen = $state(false);
  libraryVersion = $state(0);
  /** Premier lancement : bandeau d'accueil dans la bibliothèque (pas d'assistant étape par étape). */
  welcome = $state(false);
  private toastId = 1;
  /** Dernière configuration enregistrée sur le disque (référence pour « modifications non enregistrées »). */
  saved = $state.raw<Config | null>(null);
  private savedJson = $derived(JSON.stringify(this.saved));
  /** Vrai si des réglages ont été modifiés sans être enregistrés. */
  dirty = $derived(!!this.state && !!this.saved && JSON.stringify(this.state.config) !== this.savedJson);
  saving = $state(false);
  /** Mises à jour automatiques (null tant que l'état n'est pas connu). */
  update = $state<UpdateState | null>(null);
  /** Dernier export terminé : carte à glisser dans Discord (fermée par l'utilisateur). */
  doneExport = $state<Job | null>(null);
  /** Fenêtre « Partager vers… » ouverte pour ce clip (et ce montage). */
  shareFor = $state<{ media: Media; project?: any } | null>(null);
  /** Exports lancés depuis « Partager » : id → plateforme (pour proposer d'ouvrir la bonne page à la fin). */
  shareJobs: Record<string, string> = {};
  /** Plateforme du dernier export terminé lancé depuis « Partager ». */
  doneShare = $state<string | null>(null);
  private announcedUpdate: string | null = null;

  get config(): Config { return this.state!.config; }

  async init() {
    try {
      const s = await call<AppState>('etat');
      this.state = s;
      this.saved = structuredClone(s.config);
      this.stats = s.stats;
      this.jobs = s.jobs;
      this.applyTheme();
      if (!s.config.ui.firstRunDone) {
        // Premier lancement : tout est déjà réglé (détection automatique). On démarre directement.
        this.welcome = true;
        s.config.ui.firstRunDone = true;
        this.saveConfig();
        call('moteur.demarrer');
      }
      this.ready = true;
    } catch (e: any) {
      this.loadError = e?.message ?? String(e);
    }
    on('stats', (d) => (this.stats = d));
    on('config', (c: Config) => {
      if (!this.state) return;
      // Changement venu d'ailleurs (menu de la barre des tâches, raccourci…) : on garde les modifications en cours.
      const local = $state.snapshot(this.state.config) as Config;
      const base = this.saved;
      this.saved = structuredClone(c);
      this.state.config = this.dirtyAgainst(local, base) ? mergeConfig(local, base, c) : c;
      this.applyTheme();
    });
    on('export', (j: Job) => {
      const i = this.jobs.findIndex((x) => x.id === j.id);
      const before = i >= 0 ? this.jobs[i].status : null;
      if (i >= 0) this.jobs[i] = j; else this.jobs = [...this.jobs, j];
      if (j.status === 'Termine' && before !== 'Termine' && j.outputs.length) {
        this.doneShare = this.shareJobs[j.id] ?? null;
        delete this.shareJobs[j.id];
        this.doneExport = j;
        // Discord : le fichier est déjà copié, il n'y a plus qu'à le coller (Ctrl+V) dans la conversation
        if (this.doneShare === 'discord') call('fichier.copier', { fichiers: j.outputs }).catch(() => {});
      }
    });
    on('bibliotheque', () => this.libraryVersion++);
    on('maj', (u: UpdateState) => this.setUpdate(u));
    call<UpdateState>('maj.etat').then((u) => this.setUpdate(u)).catch(() => {});
    on('toast', (t) => this.toast(t.kind ?? 'info', t.text));
    on('encodeurs', (e) => { if (this.state) this.state.encoders = e; });
    on('moteur', (e) => {
      if (e.kind === 'ClipFailed' || e.kind === 'Error') this.toast('error', e.message);
    });
  }

  applyTheme() {
    const c = this.state?.config;
    if (!c) return;
    document.documentElement.dataset.theme = c.ui.theme;
  }

  private dirtyAgainst(local: Config, base: Config | null) { return !!base && JSON.stringify(local) !== JSON.stringify(base); }

  /** Enregistre la configuration complète sur le disque (le moteur l'applique immédiatement). Renvoie vrai si c'est fait. */
  async saveConfig(mutate?: (c: Config) => void): Promise<boolean> {
    if (!this.state) return false;
    clearTimeout(this.saveTimer);
    if (mutate) mutate(this.state.config);
    const snap = $state.snapshot(this.state.config) as Config;
    const previous = this.saved;
    this.saved = snap; // la réponse du moteur (événement « config ») remplace alors la copie locale
    this.saving = true;
    try {
      const r = await call<{ conflicts: string[]; config: Config }>('config.definir', { config: snap });
      this.state.conflicts = r.conflicts;
      return true;
    } catch (e: any) {
      this.saved = previous;
      this.toast('error', `Réglages non enregistrés : ${e.message}`);
      return false;
    } finally {
      this.saving = false;
    }
  }

  private setUpdate(u: UpdateState) {
    this.update = u;
    if (u.statut === 'pret' && u.nouvelle && this.announcedUpdate !== u.nouvelle) {
      this.announcedUpdate = u.nouvelle;
      this.toast('update', `ZunClip ${u.nouvelle} est disponible.`, { label: 'Faire la mise à jour', run: () => this.installUpdate() });
    }
  }

  /** Installe la mise à jour téléchargée : ZunClip se ferme et se relance tout seul. */
  async installUpdate() {
    if (this.dirty) await this.saveConfig();
    try { await call('maj.installer'); }
    catch (e: any) { this.toast('error', e.message); }
  }

  /** Réglage modifié dans l'écran Paramètres : rien n'est enregistré avant « Enregistrer ». */
  markDirty() { this.applyTheme(); }

  /** Annule les modifications non enregistrées. */
  discard() {
    if (!this.state || !this.saved) return;
    this.state.config = structuredClone(this.saved);
    this.applyTheme();
    // Le gain et le « muet » s'appliquent en direct : on remet les valeurs enregistrées
    for (const s of this.saved.audio.sources) {
      call('audio.gain', { source: s.id, db: s.gainDb }).catch(() => {});
      call('audio.muet', { source: s.id, muet: s.muted }).catch(() => {});
    }
  }

  private saveTimer = 0;
  /** Enregistrement différé (300 ms) : appelé à chaque modification d'un réglage. */
  queueSave() {
    clearTimeout(this.saveTimer);
    this.saveTimer = window.setTimeout(() => this.saveConfig(), 300);
  }

  toast(kind: Toast['kind'], text: string, action?: Toast['action']) {
    const id = this.toastId++;
    this.toasts = [...this.toasts, { id, kind, text, action }];
    if (kind !== 'update') setTimeout(() => this.dismiss(id), kind === 'error' ? 7000 : 4000); // la mise à jour reste affichée
  }
  dismiss(id: number) { this.toasts = this.toasts.filter((t) => t.id !== id); }

  /** Exécute une commande et affiche son erreur éventuelle. */
  async run<T>(cmd: string, args: Record<string, unknown> = {}, success?: string): Promise<T | undefined> {
    try {
      const r = await call<T>(cmd, args);
      if (success) this.toast('success', success);
      return r;
    } catch (e: any) {
      this.toast('error', e.message);
      return undefined;
    }
  }

  openEditor(m: Media) { this.editing = m; this.screen = 'editeur'; }
  openSettings(section?: string) { if (section) this.settingsSection = section; this.screen = 'reglages'; }
}

export const app = new App();

/** Fusion à trois : garde les valeurs modifiées localement, prend les autres de la version distante. */
function mergeConfig(local: any, base: any, remote: any): any {
  if (JSON.stringify(local) === JSON.stringify(base)) return remote;
  const isObj = (v: any) => v !== null && typeof v === 'object' && !Array.isArray(v);
  if (isObj(local) && isObj(base) && isObj(remote)) {
    const out: any = { ...remote };
    for (const k of Object.keys(local)) out[k] = k in remote ? mergeConfig(local[k], base[k], remote[k]) : local[k];
    return out;
  }
  return local;
}
