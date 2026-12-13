// Formats d'affichage (français).

export function duration(s: number): string {
  if (!isFinite(s) || s < 0) s = 0;
  const t = Math.round(s);
  const h = Math.floor(t / 3600), m = Math.floor((t % 3600) / 60), sec = t % 60;
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(sec).padStart(2, '0')}` : `${m}:${String(sec).padStart(2, '0')}`;
}

/** Timecode précis pour l'éditeur : 0:12.34 */
export function timecode(s: number, fps = 0): string {
  if (!isFinite(s) || s < 0) s = 0;
  const m = Math.floor(s / 60), sec = s - m * 60;
  if (fps > 0) {
    const whole = Math.floor(sec), frame = Math.floor((sec - whole) * fps + 1e-6);
    return `${m}:${String(whole).padStart(2, '0')}:${String(frame).padStart(2, '0')}`;
  }
  return `${m}:${sec.toFixed(2).padStart(5, '0')}`;
}

export function bytes(b: number): string {
  if (!b || b < 0) return '0 o';
  const u = ['o', 'Ko', 'Mo', 'Go', 'To'];
  let i = 0, v = b;
  while (v >= 1000 && i < u.length - 1) { v /= 1000; i++; }
  return `${v >= 100 || i === 0 ? Math.round(v) : v.toFixed(1).replace('.', ',')} ${u[i]}`;
}

const dayFmt = new Intl.DateTimeFormat('fr-FR', { weekday: 'long', day: 'numeric', month: 'long' });
const dayFmtYear = new Intl.DateTimeFormat('fr-FR', { day: 'numeric', month: 'long', year: 'numeric' });
const timeFmt = new Intl.DateTimeFormat('fr-FR', { hour: '2-digit', minute: '2-digit' });

/** « Aujourd'hui », « Hier », « mardi 8 décembre », « 3 mars 2025 » */
export function dayLabel(iso: string): string {
  const d = new Date(iso), now = new Date();
  const start = (x: Date) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const diff = Math.round((start(now) - start(d)) / 86400000);
  if (diff === 0) return "Aujourd'hui";
  if (diff === 1) return 'Hier';
  const s = d.getFullYear() === now.getFullYear() ? dayFmt.format(d) : dayFmtYear.format(d);
  return s.charAt(0).toUpperCase() + s.slice(1);
}

export const time = (iso: string) => timeFmt.format(new Date(iso));

export function relative(iso: string): string {
  const s = (Date.now() - new Date(iso).getTime()) / 1000;
  if (s < 60) return "à l'instant";
  if (s < 3600) return `il y a ${Math.floor(s / 60)} min`;
  if (s < 86400) return `il y a ${Math.floor(s / 3600)} h`;
  return dayLabel(iso).toLowerCase();
}

export const resolution = (w: number, h: number) => (h > 0 ? `${h}p` : '');

export function kindLabel(k: string): string {
  return ({ clip: 'Clip', enregistrement: 'Enregistrement', capture: 'Capture', export: 'Export', import: 'Importé' } as Record<string, string>)[k] ?? k;
}

export function db(v: number): string {
  if (v <= -89) return '−∞';
  return (v >= 0 ? '+' : '−') + Math.abs(v).toFixed(1).replace('.', ',');
}

export function plural(n: number, one: string, many: string) { return `${n} ${n > 1 ? many : one}`; }
