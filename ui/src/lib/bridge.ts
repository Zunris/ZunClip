// Communication avec le moteur (WebView2 ↔ C#). Hors de l'application (développement), une maquette répond.

type Pending = { resolve: (v: any) => void; reject: (e: Error) => void };
type Handler = (data: any) => void;

const webview = (window as any).chrome?.webview;
export const inApp = !!webview;

let nextId = 1;
const pending = new Map<number, Pending>();
const handlers = new Map<string, Set<Handler>>();

function dispatchEvent(evt: string, data: any) {
  handlers.get(evt)?.forEach((h) => { try { h(data); } catch (e) { console.error(e); } });
}

if (webview) {
  webview.addEventListener('message', (e: MessageEvent) => {
    const m = e.data;
    if (m && typeof m === 'object' && 'evt' in m) { dispatchEvent(m.evt, m.data); return; }
    const p = pending.get(m?.id);
    if (!p) return;
    pending.delete(m.id);
    if (m.ok) p.resolve(m.result);
    else p.reject(new Error(m.error ?? 'Erreur'));
  });
}

// Maquette chargée seulement en développement (absente de la version livrée).
let mock: typeof import('./mock') | null = null;
const mockReady: Promise<void> = !webview && import.meta.env.DEV
  ? import('./mock').then((m) => { mock = m; m.mockEvents(dispatchEvent); })
  : Promise.resolve();

/** Appelle une commande du moteur. Les erreurs ont un message en français prêt à afficher. */
export function call<T = any>(cmd: string, args: Record<string, unknown> = {}): Promise<T> {
  if (!webview) return mockReady.then(() => (mock ? (mock.mockCall(cmd, args) as Promise<T>) : Promise.reject(new Error('Le moteur de ZunClip est introuvable.'))));
  const id = nextId++;
  return new Promise<T>((resolve, reject) => {
    pending.set(id, { resolve, reject });
    webview.postMessage({ id, cmd, args });
  });
}

/** S'abonne à un événement poussé par le moteur. Renvoie la fonction de désabonnement. */
export function on(evt: string, h: Handler): () => void {
  if (!handlers.has(evt)) handlers.set(evt, new Set());
  handlers.get(evt)!.add(h);
  return () => handlers.get(evt)?.delete(h);
}
