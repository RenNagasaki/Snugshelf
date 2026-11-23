import type { components } from '../api/schema.gen';

export type DeviceProfile = components['schemas']['DeviceProfile'];
type VideoCodecProfile = components['schemas']['VideoCodecProfile'];
type AudioCodecProfile = components['schemas']['AudioCodecProfile'];

/**
 * Was die Erkennung braucht, in Tests ersetzbar: `isTypeSupported` von Media Source Extensions (hls.js, Remux/Transcode),
 * `canPlayType` eines `<video>` (Direct Play über `<video src>`) und `matchMedia` für HDR.
 */
export interface MediaCapabilities {
  readonly isTypeSupported?: (type: string) => boolean;
  readonly canPlayType?: (type: string) => string;
  readonly matchMedia?: (query: string) => { matches: boolean };
}

/** Die Fähigkeiten dieses Browsers (MSE, ein `<video>`, `matchMedia`). Ohne `document` (Node) leer. */
export function browserCapabilities(): MediaCapabilities {
  if (typeof document === 'undefined') return {};
  const video = document.createElement('video');
  const mse = typeof MediaSource === 'undefined' ? undefined : MediaSource;
  return {
    ...(mse ? { isTypeSupported: (type: string) => mse.isTypeSupported(type) } : {}),
    canPlayType: (type) => video.canPlayType(type),
    ...(typeof window.matchMedia === 'function' ? { matchMedia: (query: string) => window.matchMedia(query) } : {}),
  };
}

/** H.264 High in absteigenden Levels: das höchste unterstützte wird `maxLevel`. */
const h264Levels: readonly (readonly [string, string])[] = [
  ['5.2', '640034'],
  ['5.1', '640033'],
  ['5.0', '640032'],
  ['4.2', '64002A'],
  ['4.1', '640029'],
  ['4.0', '640028'],
  ['3.1', '64001F'],
];

/**
 * Geräteprofil für `POST /playback/decide` per Feature-Erkennung (PLAYBACK „Geräteprofil“, D81). Container und Codecs
 * nur aus dem Vokabular des Servers. Ein Codec zählt, wenn `<video>` ihn direkt kann (Direct Play) oder MSE ihn in fMP4
 * annimmt (HLS über hls.js). MKV meldet kein Browser verlässlich (`video/x-matroska` liefert in Chrome `""`, obwohl es
 * manche Dateien abspielt), MKV geht deshalb immer über Remux. Untertitel: nur WebVTT, Bild-Untertitel brennt der Server ein.
 * AAC meldet höchstens 6 Kanäle (Browser mischen herunter, 7.1 wird umkodiert). Keine Bitrate und keine Auflösung:
 * Grenzen setzen Präferenz (`maxQuality`) und Server (`MaxRemoteBitrate`).
 */
export function detectDeviceProfile(caps: MediaCapabilities = browserCapabilities()): DeviceProfile {
  const mse = (type: string) => caps.isTypeSupported?.(type) ?? false;
  const native = (type: string) => (caps.canPlayType?.(type) ?? '') !== '';
  const either = (type: string) => mse(type) || native(type);

  const hls = mse('video/mp4; codecs="avc1.64001F,mp4a.40.2"') || native('application/vnd.apple.mpegurl');
  const containers: string[] = [];
  if (native('video/mp4')) containers.push('mp4');
  if (native('video/webm')) containers.push('webm');
  if (hls) containers.push('hls-fmp4');

  const video: VideoCodecProfile[] = [];
  const h264 = h264Levels.find(([, code]) => either(`video/mp4; codecs="avc1.${code}"`));
  if (h264) video.push({ codec: 'h264', maxLevel: h264[0] });
  else if (either('video/mp4; codecs="avc1.42E01E"')) video.push({ codec: 'h264', maxLevel: '3.0' });
  const hdrScreen = caps.matchMedia?.('(dynamic-range: high)').matches ?? false;
  if (either('video/mp4; codecs="hvc1.1.6.L120.90"') || either('video/mp4; codecs="hev1.1.6.L120.90"')) {
    const main10 = either('video/mp4; codecs="hvc1.2.4.L153.90"');
    video.push(hdrScreen && main10 ? { codec: 'hevc', hdr: ['hdr10', 'hlg'] } : { codec: 'hevc' });
  }
  if (either('video/mp4; codecs="av01.0.08M.08"') || either('video/webm; codecs="av01.0.08M.08"')) {
    const av110 = either('video/mp4; codecs="av01.0.08M.10"');
    video.push(hdrScreen && av110 ? { codec: 'av1', hdr: ['hdr10', 'hlg'] } : { codec: 'av1' });
  }
  if (either('video/webm; codecs="vp09.00.10.08"') || either('video/mp4; codecs="vp09.00.10.08"')) video.push({ codec: 'vp9' });

  const audio: AudioCodecProfile[] = [];
  if (either('audio/mp4; codecs="mp4a.40.2"')) audio.push({ codec: 'aac', maxChannels: 6 });
  if (either('audio/mp4; codecs="opus"') || either('audio/webm; codecs="opus"')) audio.push({ codec: 'opus' });
  if (either('audio/mp4; codecs="mp4a.69"') || native('audio/mpeg')) audio.push({ codec: 'mp3' });
  if (either('audio/mp4; codecs="fLaC"') || native('audio/flac')) audio.push({ codec: 'flac' });
  if (either('audio/mp4; codecs="ac-3"')) audio.push({ codec: 'ac3', maxChannels: 6 });
  if (either('audio/mp4; codecs="ec-3"')) audio.push({ codec: 'eac3' });
  if (native('audio/webm; codecs="vorbis"')) audio.push({ codec: 'vorbis' });

  return { containers, video, audio, subtitles: { text: ['webvtt'], image: false } };
}
