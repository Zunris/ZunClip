// Estimation du poids des vidéos, calculée en direct depuis les réglages.
// Même formule que le moteur (CaptureSession.BuildParams et RecorderEngine.EstimateBufferBytes).
import type { AppState, Config } from './types';

/** Taille de sortie de la capture (jamais d'agrandissement au-delà de l'écran). */
export function outputSize(state: AppState, cfg: Config = state.config): { w: number; h: number } {
  const d = state.displays.find((x) => x.id === cfg.capture.monitorDevice) ?? state.displays.find((x) => x.primary) ?? { width: 1920, height: 1080 };
  const v = cfg.video;
  if (v.resolution === 'custom') return { w: Math.min(v.customWidth, d.width), h: Math.min(v.customHeight, d.height) };
  const target = v.resolution === 'native' ? d.height : Number(v.resolution);
  const h = Math.min(target, d.height);
  return { w: Math.round((d.width * h) / d.height / 2) * 2, h };
}

/** Débit vidéo moyen (kb/s) d'un préréglage, comme le moteur. */
export function videoKbps(cfg: Config, w: number, h: number, preset = cfg.video.preset, codec = cfg.video.codec): number {
  const v = cfg.video;
  const pixelRate = (w * h * v.fps) / (1920 * 1080 * 60);
  let rate = preset === 'light' ? 8000 * pixelRate : preset === 'balanced' ? 16000 * pixelRate : preset === 'max' ? 40000 * pixelRate
    : preset === 'lossless' ? 200000 * pixelRate : v.bitrateKbps;
  if (codec !== 'h264' && preset !== 'custom') rate *= 0.7;
  rate = Math.min(400000, Math.max(2000, rate));
  // Qualité constante : le débit varie ; même marge que le moteur
  const cqp = preset === 'lossless' || (preset === 'custom' && v.rateControl === 'cqp');
  return cqp ? rate * 2 : rate * 1.1;
}

/** Débit audio total (kb/s) : une piste par source active, plus la piste Mix. */
export function audioKbps(cfg: Config): number {
  const tracks = cfg.audio.sources.filter((s) => s.enabled).length + (cfg.audio.mixTrack ? 1 : 0);
  return cfg.audio.codec === 'flac' ? 900 * tracks : cfg.audio.bitrateKbps * tracks;
}

/** Octets par seconde de vidéo enregistrée avec les réglages donnés. */
export function bytesPerSecond(state: AppState, cfg: Config = state.config, preset = cfg.video.preset, codec = cfg.video.codec): number {
  const { w, h } = outputSize(state, cfg);
  return ((videoKbps(cfg, w, h, preset, codec) + audioKbps(cfg)) * 1000) / 8;
}
