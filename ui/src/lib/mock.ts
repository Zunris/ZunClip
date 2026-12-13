// Maquette utilisée UNIQUEMENT hors de l'application (développement de l'interface dans un navigateur).
// Aucune image ni vidéo factice : les cartes affichent un emplacement vide.
// Elle imite les réponses du moteur avec des données plausibles.
import type { AppState, Config, Media, Preset, Job, Project } from './types';

const games = ['Valorant', 'Apex Legends', 'Counter-Strike 2', 'Rocket League', 'Fortnite', 'Bureau'];
const now = Date.now();
const H = 3600_000;

function mkMedia(i: number): Media {
  const game = games[i % games.length];
  const kind = i % 9 === 4 ? 'enregistrement' : i % 7 === 3 ? 'capture' : i === 2 ? 'export' : 'clip';
  const dur = kind === 'capture' ? 0 : kind === 'enregistrement' ? 1460 + i * 33 : [30, 45, 30, 60, 20, 120, 30][i % 7];
  const created = new Date(now - (i < 5 ? i * 0.7 * H : i < 9 ? 26 * H + i * H : (i * 9) * H)).toISOString();
  return {
    id: i + 1, path: `C:\\Users\\Joueur\\Videos\\ZunClip\\${game}\\${game}_2026-12-1${i % 3}_21-0${i % 10}.mp4`,
    name: `${game}_2026-12-12_21-0${i % 10}`, ext: kind === 'capture' ? 'png' : 'mp4', kind: kind as Media['kind'],
    title: i === 0 ? 'Ace sur Haven' : i === 3 ? 'Clutch 1v3 final' : i === 6 ? 'Lancement de la saison' : '', game, gameExe: game.toLowerCase().replace(/ /g, '') + '.exe',
    created, duration: dur, size: Math.round((dur || 1) * 3.1e6 + 840_000), width: 1920, height: 1080, fps: kind === 'capture' ? 0 : 60, vcodec: 'h264',
    audio: kind === 'capture' ? [] : ['Mix', `Jeu (${game})`, 'Discord', 'Micro'], favorite: i % 5 === 0, tags: i % 4 === 0 ? ['ranked'] : i === 3 ? ['clutch', 'ranked'] : [],
    note: '', markers: dur > 20 ? [dur * 0.62] : [], trashed: null, thumb: null, url: null, image: null,
    probed: true, playable: true,
  };
}
let media: Media[] = Array.from({ length: 22 }, (_, i) => mkMedia(i));

const presets: Preset[] = [
  ['tiktok', 'TikTok, Shorts, Reels', 'Vertical', 1080, 1920, 'center'], ['youtube-1080', 'YouTube 1080p', 'YouTube', 1920, 1080, 'none'],
  ['youtube-1440', 'YouTube 1440p', 'YouTube', 2560, 1440, 'none'], ['youtube-4k', 'YouTube 4K', 'YouTube', 3840, 2160, 'none'],
  ['discord-10', 'Discord 10 Mo', 'Discord', 0, 0, 'none'], ['discord-25', 'Discord 25 Mo', 'Discord', 0, 0, 'none'],
  ['discord-50', 'Discord 50 Mo (Nitro Basic)', 'Discord', 0, 0, 'none'], ['discord-500', 'Discord 500 Mo (Nitro)', 'Discord', 0, 0, 'none'],
  ['twitter', 'X (Twitter)', 'Réseaux', 0, 1080, 'none'], ['instagram-1x1', 'Instagram carré 1:1', 'Réseaux', 1080, 1080, 'center'],
  ['instagram-4x5', 'Instagram portrait 4:5', 'Réseaux', 1080, 1350, 'center'], ['original', "Qualité d'origine (MP4)", 'Fichier', 0, 0, 'none'],
  ['mkv-pistes', 'MKV, toutes les pistes audio', 'Fichier', 0, 0, 'none'], ['webm', 'WebM (VP9)', 'Fichier', 0, 0, 'none'],
  ['gif', 'GIF', 'Image animée', 480, 0, 'none'], ['webp', 'WebP animé', 'Image animée', 640, 0, 'none'],
  ['mp3', 'MP3 (mix)', 'Audio', 0, 0, 'none'], ['wav', 'WAV (mix)', 'Audio', 0, 0, 'none'], ['pistes', 'Pistes séparées (WAV)', 'Audio', 0, 0, 'none'],
].map(([id, name, group, width, height, crop]) => ({
  id, name, group, builtIn: true, width, height, fps: id === 'tiktok' ? 60 : 0, codec: id === 'gif' ? 'gif' : id === 'webp' ? 'webp' : id === 'mp3' ? 'mp3' : 'h264',
  container: id === 'gif' ? 'gif' : id === 'webp' ? 'webp' : id === 'mp3' ? 'mp3' : id === 'wav' || id === 'pistes' ? 'wav' : id === 'mkv-pistes' ? 'mkv' : id === 'webm' ? 'webm' : 'mp4',
  bitrateKbps: 0, quality: 20, targetSizeMb: String(id).startsWith('discord') ? Number(String(id).split('-')[1]) : 0, crop, audioTracks: id === 'pistes' || id === 'mkv-pistes' ? 'all' : 'mix',
  audioBitrateKbps: 192, useHardware: true,
})) as Preset[];

const config: Config = {
  version: 1,
  general: { lowProcessPriority: true, lowEndMode: false, onBattery: 'reduceQuality', showPerformanceOverlay: false, checkForUpdates: false, pauseOnLock: true },
  capture: { mode: 'monitor', monitorDevice: '', windowExe: '', windowTitle: '', regionX: 0, regionY: 0, regionWidth: 1280, regionHeight: 720, method: 'auto', captureCursor: true, hdr: 'toneMapToSdr', adapter: '', webcam: { enabled: false, deviceName: '', width: 1280, height: 720, fps: 30 } },
  video: { encoder: 'auto', codec: 'h264', resolution: 'native', customWidth: 1920, customHeight: 1080, fps: 60, preset: 'balanced', rateControl: 'vbr', bitrateKbps: 25000, quality: 21, gopSeconds: 1, autoConvertToMp4: true, keepMkvAfterConvert: false },
  buffer: { enabled: true, durationSeconds: 120, storage: 'ram', diskFolder: '', saveAfterSeconds: 0, defaultClipSeconds: 30 },
  audio: {
    codec: 'aac', bitrateKbps: 192, mixTrack: true, sources: [
      { id: 'jeu', name: 'Jeu', kind: 'activeGame', deviceId: 'default', outputDeviceId: '', processNames: '', enabled: true, inMix: true, gainDb: 0, muted: false, pushToTalk: false, pushToTalkKey: 'Mouse5', pushToTalkReleaseMs: 200, noiseSuppression: false, noiseGate: false, gateThresholdDb: -45, compressor: false },
      { id: 'discord', name: 'Discord', kind: 'application', deviceId: 'default', outputDeviceId: '', processNames: 'discord.exe;discordcanary.exe;discordptb.exe', enabled: true, inMix: true, gainDb: -3, muted: false, pushToTalk: false, pushToTalkKey: 'Mouse5', pushToTalkReleaseMs: 200, noiseSuppression: false, noiseGate: false, gateThresholdDb: -45, compressor: false },
      { id: 'systeme', name: 'Reste du PC', kind: 'systemExceptSelf', deviceId: 'default', outputDeviceId: '', processNames: '', enabled: false, inMix: false, gainDb: 0, muted: false, pushToTalk: false, pushToTalkKey: 'Mouse5', pushToTalkReleaseMs: 200, noiseSuppression: false, noiseGate: false, gateThresholdDb: -45, compressor: false },
      { id: 'micro', name: 'Micro', kind: 'inputDevice', deviceId: 'communications', outputDeviceId: '', processNames: '', enabled: true, inMix: true, gainDb: 0, muted: false, pushToTalk: false, pushToTalkKey: 'Mouse5', pushToTalkReleaseMs: 200, noiseSuppression: true, noiseGate: false, gateThresholdDb: -45, compressor: false },
    ],
  },
  hotkeys: [
    { action: 'saveClip', keys: 'Alt+F10', seconds: 0, enabled: true }, { action: 'saveClip', keys: 'Alt+F8', seconds: 120, enabled: false },
    { action: 'toggleRecording', keys: 'Alt+F9', seconds: 0, enabled: true }, { action: 'screenshot', keys: 'Alt+F12', seconds: 0, enabled: true },
    { action: 'marker', keys: 'Alt+F7', seconds: 0, enabled: true }, { action: 'toggleMic', keys: 'Alt+F6', seconds: 0, enabled: false }, { action: 'toggleBuffer', keys: 'Alt+F11', seconds: 0, enabled: false }, { action: 'toggleDesktopCapture', keys: 'Alt+P', seconds: 0, enabled: false },
  ],
  library: { rootFolder: 'C:\\Users\\Joueur\\Videos\\ZunClip', namingPattern: '{jeu}_{date}_{heure}', folderPerGame: true, autoDeleteDays: 0, maxSizeGb: 0, screenshotFormat: 'png', jpegQuality: 92, lowDiskWarningGb: 5 },
  privacy: { hiddenWindows: ['1password.exe', 'bitwarden.exe', 'keepass.exe', 'keepassxc.exe'], style: 'blur' },
  games: { autoDetect: true, useDiscordList: true, autoStartBufferOnGame: false, autoStopBufferOnExit: false, customGames: [], excluded: [], profiles: [] },
  notifications: { enabled: true, sound: true, popup: true, soundVolume: 0.5 },
  api: { enabled: false, port: 47920, token: '4f1c9a7e2b8d4e11' },
  ui: { theme: 'dark', accent: '#3DDC97', startWithWindows: false, startMinimized: true, firstRunDone: !location.search.includes('assistant'), closeToTray: true },
  share: { discordWebhookUrl: '' },
  customExportPresets: [],
};

let buffer = 74, recording = false, recSec = 0;
const state = (): AppState => ({
  version: '1.0.0', portable: false, config, conflicts: ['Alt+F10 : déjà utilisé par NVIDIA App (désactivez ce raccourci dans NVIDIA App ou choisissez-en un autre)'],
  stats: stats(), encoders: [
    { name: 'h264_nvenc', label: 'NVIDIA H.264', codec: 'H264', hw: true, vendor: 'NVIDIA' }, { name: 'hevc_nvenc', label: 'NVIDIA HEVC', codec: 'Hevc', hw: true, vendor: 'NVIDIA' },
    { name: 'av1_nvenc', label: 'NVIDIA AV1', codec: 'Av1', hw: true, vendor: 'NVIDIA' }, { name: 'libopenh264', label: 'OpenH264 H.264 (processeur)', codec: 'H264', hw: false, vendor: 'OpenH264' },
  ],
  gpu: 'NVIDIA GeForce RTX 4060',
  displays: [
    { id: '\\\\.\\DISPLAY1', name: 'XF270 M3', label: 'XF270 M3 — 1920×1080 @ 180 Hz', width: 1920, height: 1080, hz: 180, hdr: false, primary: true, adapter: 'NVIDIA GeForce RTX 4060' },
    { id: '\\\\.\\DISPLAY2', name: 'L21500WDS', label: 'L21500WDS — 1920×1080 @ 59 Hz', width: 1920, height: 1080, hz: 59, hdr: false, primary: false, adapter: 'NVIDIA GeForce RTX 4060' },
  ],
  adapters: [{ index: 0, name: 'NVIDIA GeForce RTX 4060', vendor: 'NVIDIA', memory: 7956 }, { index: 1, name: 'AMD Radeon(TM) Graphics', vendor: 'AMD', memory: 485 }],
  audio: {
    perApp: true,
    outputs: [
      { id: 'o1', name: 'Casque (Arctis Nova Pro Wireless)', isInput: false, isDefault: true, isDefaultCommunications: false, format: '48 kHz, 2 canaux, 32 bits float' },
      { id: 'o2', name: 'Haut-parleurs (Realtek(R) Audio)', isInput: false, isDefault: false, isDefaultCommunications: false, format: '48 kHz, 2 canaux, 32 bits float' },
    ],
    inputs: [
      { id: 'i1', name: 'Microphone (Arctis Nova Pro Wireless)', isInput: true, isDefault: true, isDefaultCommunications: true, format: '48 kHz, 1 canal, 16 bits' },
      { id: 'i2', name: 'Microphone (Streamplify CAM PLUS Mic)', isInput: true, isDefault: false, isDefaultCommunications: false, format: '48 kHz, 2 canaux, 32 bits float' },
    ],
  },
  presets, jobs: [], paths: { config: '%APPDATA%\\ZunClip\\config.json', logs: '%LOCALAPPDATA%\\ZunClip\\logs', data: '%LOCALAPPDATA%\\ZunClip', clips: config.library.rootFolder, defaultClips: config.library.rootFolder },
  startup: false, rnnoise: false, memoryGb: 31.1, bufferEstimate: { bytes: 397_000_000, perMinute: 198_500_000 },
});

const stats = () => ({
  state: 'Running' as const, source: 'Écran XF270 M3', encoder: 'h264_nvenc', width: 1920, height: 1080, fps: 60, captureFps: 143, frameMs: 1.9,
  framesEncoded: 41820, framesDuplicated: 210, framesSkipped: 0, buffer, bufferTarget: 120, bufferBytes: buffer * 3.3e6, storage: 'RAM',
  recording, recordingSeconds: recSec, recordingBytes: recSec * 3.2e6, game: 'Valorant', audioTracks: 4, cpu: 1.2, memory: 412_000_000, micMuted: false,
});

let emit: (evt: string, data: any) => void = () => {};
export function mockEvents(dispatch: (evt: string, data: any) => void) {
  emit = dispatch;
  setInterval(() => { buffer = Math.min(120, buffer + 1); if (recording) recSec++; dispatch('stats', stats()); }, 1000);
}

let meters: number | null = null;
const jobs: Job[] = [];

export async function mockCall(cmd: string, args: any): Promise<any> {
  await new Promise((r) => setTimeout(r, 60 + Math.random() * 80));
  switch (cmd) {
    case 'etat': return state();
    case 'biblio.liste': {
      const q = args.requete ?? {};
      let list = media.filter((m) => (q.trash ? m.trashed : !m.trashed));
      if (q.game) list = list.filter((m) => m.game === q.game);
      if (q.kind) list = list.filter((m) => m.kind === q.kind);
      if (q.favoritesOnly) list = list.filter((m) => m.favorite);
      if (q.search) list = list.filter((m) => (m.title + m.game + m.name + m.tags.join(' ')).toLowerCase().includes(String(q.search).toLowerCase()));
      const key = q.sort ?? 'date';
      list.sort((a, b) => key === 'duree' ? a.duration - b.duration : key === 'taille' ? a.size - b.size : key === 'jeu' ? a.game.localeCompare(b.game) : a.created.localeCompare(b.created));
      if (q.descending !== false) list.reverse();
      return list;
    }
    case 'biblio.element': return media.find((m) => m.id === args.id) ?? null;
    case 'biblio.usage': {
      const by = new Map<string, { count: number; bytes: number }>();
      for (const m of media.filter((m) => !m.trashed)) { const g = by.get(m.game) ?? { count: 0, bytes: 0 }; g.count++; g.bytes += m.size; by.set(m.game, g); }
      return { total: media.reduce((a, m) => a + m.size, 0), trash: 0, count: media.length, trashCount: media.filter((m) => m.trashed).length, free: 412e9, disk: 1000e9,
        games: [...by].map(([game, v]) => ({ game, exe: '', count: v.count, bytes: v.bytes, icon: null })) };
    }
    case 'biblio.tags': return ['clutch', 'ranked'];
    case 'biblio.favori': { const m = media.find((x) => x.id === args.id); if (m) m.favorite = args.valeur; return true; }
    case 'biblio.titre': { const m = media.find((x) => x.id === args.id); if (m) m.title = args.valeur; return true; }
    case 'biblio.corbeille': for (const id of args.ids) { const m = media.find((x) => x.id === id); if (m) m.trashed = new Date().toISOString(); } return true;
    case 'biblio.restaurer': for (const id of args.ids) { const m = media.find((x) => x.id === id); if (m) m.trashed = null; } return true;
    case 'biblio.supprimer': media = media.filter((m) => !args.ids.includes(m.id)); return true;
    case 'biblio.sources-import': return [{ name: 'NVIDIA ShadowPlay / NVIDIA App', path: 'C:\\Users\\Joueur\\Videos\\NVIDIA' }, { name: 'Medal', path: 'C:\\Users\\Joueur\\Videos\\Medal' }];
    case 'export.prereglages': return presets;
    case 'export.estimer': return { bytes: args.prereglage?.targetSizeMb ? args.prereglage.targetSizeMb * 0.93e6 : 48_200_000, width: args.prereglage?.width || 1920, height: args.prereglage?.height || 1080, fps: 60, duration: 30, warning: null, encoder: 'h264_nvenc' };
    case 'export.lancer': {
      const j: Job = { id: String(Date.now()), title: 'Ace sur Haven', preset: args.prereglage.name, status: 'EnCours', progress: 0, error: null, warning: null, outputs: [], bytes: 0, estimated: 48e6, remaining: 12, created: new Date().toISOString() };
      jobs.push(j);
      const t = setInterval(() => { j.progress = Math.min(1, j.progress + 0.07); if (j.progress >= 1) { j.status = 'Termine'; j.bytes = 47.1e6; clearInterval(t); } emit('export', { ...j }); }, 400);
      return j;
    }
    case 'export.liste': return jobs;
    case 'projet.charger': {
      const m = media.find((x) => x.id === args.id)!;
      const p: Project = {
        version: 1, mediaId: m.id, name: m.title || m.name, modified: '', segments: [{ source: m.path, mediaId: m.id, in: 0, out: m.duration, speed: 1, speedEnd: null }],
        tracks: m.audio.map((n, i) => ({ index: i, name: n, enabled: i > 0, volume: 1, curve: [] })),
        audioFadeIn: 0, audioFadeOut: 0, videoFadeIn: 0, videoFadeOut: 0, music: null, texts: [], blurs: [], zooms: [], webcam: null, captions: [],
        captionStyle: { color: '#FFFFFF', highlight: '#3DDC97', y: 0.72, size: 0.065, uppercase: true, wordByWord: true },
        vertical: { mode: 'center', cropX: [], webcamRect: { x: 0.75, y: 0, w: 0.25, h: 0.25 }, webcamShare: 0.38 },
      };
      return { project: p, media: m, saved: false };
    }
    case 'projet.forme-onde': return Array.from({ length: args.points ?? 1200 }, (_, i) => Math.abs(Math.sin(i / 17) * Math.sin(i / 3.1)) * (0.25 + 0.6 * ((i * 7919) % 97) / 97) * (args.piste === 3 ? 0.5 : 1));
    case 'projet.vignettes': return null;
    case 'audio.vumetres':
      if (args.actif && meters == null) meters = window.setInterval(() => {
        const t = Date.now() / 1000;
        emit('niveaux', config.audio.sources.filter((s) => s.enabled).map((s, i) => ({ id: s.id, name: s.name, peak: -6 - 20 * Math.abs(Math.sin(t * (1.3 + i) + i)), rms: -18 - 18 * Math.abs(Math.sin(t * (1.1 + i))), muted: false, active: true, status: '' })));
      }, 50);
      if (!args.actif && meters != null) { clearInterval(meters); meters = null; }
      return true;
    case 'audio.peripheriques': return state().audio;
    case 'applications': return [{ exe: 'discord.exe', name: 'Discord', title: 'Discord' }, { exe: 'spotify.exe', name: 'Spotify', title: 'Spotify Premium' }, { exe: 'valorant.exe', name: 'VALORANT', title: 'VALORANT' }];
    case 'fenetres': return [{ exe: 'valorant.exe', title: 'VALORANT' }];
    case 'ecrans': return state().displays;
    case 'config.definir': Object.assign(config, args.config); return { conflicts: [], config };
    case 'moteur.clip': emit('notification', { title: 'Clip sauvegardé', detail: 'Valorant, 0:30' }); return 'x';
    case 'moteur.enregistrement': recording = !recording; recSec = 0; return recording;
    case 'jeux.connus': return [{ exe: 'valorant.exe', name: 'VALORANT' }, { exe: 'r5apex.exe', name: 'Apex Legends' }, { exe: 'cs2.exe', name: 'Counter-Strike 2' }];
    case 'raccourci.capturer': await new Promise((r) => setTimeout(r, 1200)); return 'Alt+F10';
    case 'licences': return 'FFmpeg — LGPL 2.1+\nGeist — SIL Open Font License 1.1\nLucide — ISC';
    default: return true;
  }
}
