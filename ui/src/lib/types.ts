// Types échangés avec le moteur C# (noms en camelCase, énumérations en chaînes camelCase).

export type Media = {
  id: number; path: string; name: string; ext: string; kind: 'clip' | 'enregistrement' | 'capture' | 'export' | 'import';
  title: string; game: string; gameExe: string; created: string; duration: number; size: number;
  width: number; height: number; fps: number; vcodec: string; audio: string[];
  favorite: boolean; tags: string[]; note: string; markers: number[]; trashed: string | null;
  thumb: string | null; url: string | null; image: string | null; probed: boolean; playable: boolean;
};

export type Stats = {
  state: 'Stopped' | 'Starting' | 'Running' | 'Restarting' | 'Paused' | 'Error' | 'WaitingForGame';
  source: string; encoder: string; width: number; height: number; fps: number; captureFps: number; frameMs: number;
  framesEncoded: number; framesDuplicated: number; framesSkipped: number;
  buffer: number; bufferTarget: number; bufferBytes: number; storage: string;
  recording: boolean; recordingSeconds: number; recordingBytes: number; game: string | null;
  audioTracks: number; cpu: number; memory: number; micMuted: boolean;
};

export type UpdateState = {
  disponible: boolean; statut: 'indisponible' | 'attente' | 'verification' | 'telechargement' | 'pret' | 'ajour' | 'erreur';
  progression: number; version: string; nouvelle: string | null; erreur: string | null; derniereVerif: string | null; depot: string;
};
export type AudioSourceKind = 'outputDevice' | 'inputDevice' | 'application' | 'activeGame' | 'systemExceptSelf';
export type AudioSource = {
  id: string; name: string; kind: AudioSourceKind; deviceId: string; outputDeviceId: string; processNames: string; enabled: boolean; inMix: boolean;
  gainDb: number; muted: boolean; pushToTalk: boolean; pushToTalkKey: string; pushToTalkReleaseMs: number;
  noiseSuppression: boolean; noiseGate: boolean; gateThresholdDb: number; compressor: boolean;
};
export type HotkeyAction = 'saveClip' | 'toggleRecording' | 'screenshot' | 'marker' | 'toggleMic' | 'toggleBuffer' | 'toggleDesktopCapture';
export type Hotkey = { action: HotkeyAction; keys: string; seconds: number; enabled: boolean };
export type GameProfile = {
  exe: string; name: string; enabled: boolean; fps: number | null; resolution: string | null; bitrateKbps: number | null;
  codec: string | null; preset: string | null; bufferSeconds: number | null; captureMode: string | null; disabledAudioSources: string[];
};

export type Config = {
  version: number;
  general: { lowProcessPriority: boolean; lowEndMode: boolean; onBattery: 'nothing' | 'reduceQuality' | 'pause'; showPerformanceOverlay: boolean; checkForUpdates: boolean; pauseOnLock: boolean };
  capture: { mode: 'monitor' | 'window' | 'activeGame' | 'region'; monitorDevice: string; windowExe: string; windowTitle: string; regionX: number; regionY: number; regionWidth: number; regionHeight: number; method: 'auto' | 'wgc' | 'dxgi'; captureCursor: boolean; hdr: 'toneMapToSdr' | 'keepHdr'; adapter: string; webcam: { enabled: boolean; deviceName: string; width: number; height: number; fps: number } };
  video: { encoder: string; codec: 'h264' | 'hevc' | 'av1'; resolution: string; customWidth: number; customHeight: number; fps: number; preset: 'light' | 'balanced' | 'max' | 'lossless' | 'custom'; rateControl: 'cbr' | 'vbr' | 'cqp'; bitrateKbps: number; quality: number; gopSeconds: number; autoConvertToMp4: boolean; keepMkvAfterConvert: boolean };
  buffer: { enabled: boolean; durationSeconds: number; storage: 'ram' | 'disk'; diskFolder: string; saveAfterSeconds: number; defaultClipSeconds: number };
  audio: { sources: AudioSource[]; codec: 'aac' | 'opus' | 'flac'; bitrateKbps: number; mixTrack: boolean };
  hotkeys: Hotkey[];
  library: { rootFolder: string; namingPattern: string; folderPerGame: boolean; autoDeleteDays: number; maxSizeGb: number; screenshotFormat: string; jpegQuality: number; lowDiskWarningGb: number };
  privacy: { hiddenWindows: string[]; style: 'black' | 'blur' };
  games: { autoDetect: boolean; useDiscordList: boolean; autoStartBufferOnGame: boolean; autoStopBufferOnExit: boolean; customGames: { exe: string; name: string }[]; excluded: string[]; profiles: GameProfile[] };
  notifications: { enabled: boolean; sound: boolean; popup: boolean; soundVolume: number };
  api: { enabled: boolean; port: number; token: string };
  ui: { theme: 'dark' | 'light'; accent: string; startWithWindows: boolean; startMinimized: boolean; firstRunDone: boolean; closeToTray: boolean };
  share: { discordWebhookUrl: string };
  customExportPresets: Preset[];
};

export type CropMode = 'none' | 'center' | 'manual' | 'blurBackground' | 'webcamTop';
export type Preset = {
  id: string; name: string; group: string; builtIn: boolean; width: number; height: number; fps: number; codec: string; container: string;
  bitrateKbps: number; quality: number; targetSizeMb: number; crop: CropMode; audioTracks: 'mix' | 'all' | 'none'; audioBitrateKbps: number; useHardware: boolean;
};

export type Job = {
  id: string; title: string; preset: string; status: 'EnAttente' | 'EnCours' | 'Termine' | 'Echec' | 'Annule';
  progress: number; error: string | null; warning: string | null; outputs: string[]; bytes: number; estimated: number; remaining: number | null; created: string;
};

export type Display = { id: string; name: string; label: string; width: number; height: number; hz: number; hdr: boolean; primary: boolean; adapter: string };
export type Encoder = { name: string; label: string; codec: string; hw: boolean; vendor: string };
export type AudioDevice = { id: string; name: string; isInput: boolean; isDefault: boolean; isDefaultCommunications: boolean; format: string };

export type AppState = {
  version: string; portable: boolean; config: Config; stats: Stats; conflicts: string[]; encoders: Encoder[]; gpu: string | null;
  displays: Display[]; adapters: { index: number; name: string; vendor: string; memory: number }[];
  audio: { outputs: AudioDevice[]; inputs: AudioDevice[]; perApp: boolean };
  presets: Preset[]; jobs: Job[]; paths: { config: string; logs: string; data: string; clips: string; defaultClips: string };
  startup: boolean; rnnoise: boolean; memoryGb: number; bufferEstimate: { bytes: number; perMinute: number };
};

export type Level = { id: string; name: string; peak: number; rms: number; muted: boolean; active: boolean; status: string };

export type Usage = { total: number; trash: number; count: number; trashCount: number; free: number; disk: number; games: { game: string; exe: string; count: number; bytes: number; icon: string | null }[] };

// ── Projet de montage (miroir de EditProject) ──
export type KeyValue = { time: number; value: number };
export type Segment = { source: string; mediaId: number; in: number; out: number; speed: number; speedEnd: number | null };
export type TrackMix = { index: number; name: string; enabled: boolean; volume: number; curve: KeyValue[] };
export type TextOverlay = { text: string; start: number; end: number; x: number; y: number; size: number; color: string; style: 'contour' | 'boite' | 'simple' };
export type BlurZone = { x: number; y: number; w: number; h: number; start: number; end: number };
export type ZoomKey = { time: number; zoom: number; centerX: number; centerY: number };
export type Rect = { x: number; y: number; w: number; h: number };
export type Caption = { start: number; end: number; text: string; words: { start: number; end: number; text: string }[] };
export type Project = {
  version: number; mediaId: number; name: string; modified: string; segments: Segment[]; tracks: TrackMix[];
  audioFadeIn: number; audioFadeOut: number; videoFadeIn: number; videoFadeOut: number;
  music: { path: string; start: number; offset: number; volume: number; fadeIn: number; fadeOut: number } | null;
  texts: TextOverlay[]; blurs: BlurZone[]; zooms: ZoomKey[];
  webcam: { source: Rect; dest: Rect; streamIndex: number } | null;
  captions: Caption[]; captionStyle: { color: string; highlight: string; y: number; size: number; uppercase: boolean; wordByWord: boolean };
  vertical: { mode: CropMode; position?: number; cropX: KeyValue[]; webcamRect: Rect; webcamShare: number };
};
