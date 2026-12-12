/** Pure helpers of the YouTube library (D155 (i)): follow input, the embed URL and the player's postMessage protocol. */

export const maxFollowInputs = 100;

export const playerOrigin = 'https://www.youtube-nocookie.com';

/** Share of the duration after which a video counts as watched. */
export const watchedShare = 0.9;

/** Seconds of progress between two stored positions. */
export const positionStepSeconds = 15;

/** Resume only from this far in; earlier the video starts from the beginning. */
export const resumeFromSeconds = 5;

export const maxPositionSeconds = 604_800;

/** Channel ids, channel URLs and handles from free text: one per line, comma or space; trimmed, unique, in order. */
export function parseChannelInputs(text: string): string[] {
  const seen = new Set<string>();
  for (const part of text.split(/[\s,]+/u)) {
    if (part !== '') seen.add(part);
  }
  return [...seen];
}

export function chunk<T>(list: readonly T[], size: number): T[][] {
  const chunks: T[][] = [];
  for (let i = 0; i < list.length; i += size) chunks.push(list.slice(i, i + size));
  return chunks;
}

export function embedUrl(videoId: string, origin: string, startSeconds: number): string {
  const query = new URLSearchParams({ enablejsapi: '1', origin, rel: '0', playsinline: '1' });
  if (startSeconds > 0) query.set('start', String(Math.floor(startSeconds)));
  return `${playerOrigin}/embed/${encodeURIComponent(videoId)}?${query.toString()}`;
}

export function watchOnYouTubeUrl(videoId: string): string {
  return `https://www.youtube.com/watch?v=${encodeURIComponent(videoId)}`;
}

export function startSeconds(video: { readonly watched: boolean; readonly positionSeconds: number | string | null }): number {
  const position = Number(video.positionSeconds ?? 0);
  return !video.watched && Number.isFinite(position) && position >= resumeFromSeconds ? Math.floor(position) : 0;
}

/** Messages the page sends: `listening` starts the deliveries, `addEventListener` subscribes the named events. */
export function handshakeMessages(id: string): string[] {
  return [
    JSON.stringify({ event: 'listening', id, channel: 'widget' }),
    ...['onReady', 'onStateChange', 'onError'].map((name) => JSON.stringify({ event: 'command', func: 'addEventListener', args: [name], id, channel: 'widget' })),
  ];
}

export const playerStates = { ended: 0, playing: 1, paused: 2 } as const;

export type PlayerMessage =
  | { readonly kind: 'ready' }
  | { readonly kind: 'progress'; readonly currentTime: number | null; readonly duration: number | null; readonly state: number | null }
  | { readonly kind: 'state'; readonly state: number }
  | { readonly kind: 'error'; readonly code: number };

const finite = (value: unknown): number | null => (typeof value === 'number' && Number.isFinite(value) ? value : null);

/** One message of the embedded player, or null for anything else (other frames, other shapes). */
export function parsePlayerMessage(data: unknown): PlayerMessage | null {
  if (typeof data !== 'string' || data.length > 100_000) return null;
  let message: unknown;
  try {
    message = JSON.parse(data);
  } catch {
    return null;
  }
  if (typeof message !== 'object' || message === null) return null;
  const { event, info } = message as { event?: unknown; info?: unknown };
  switch (event) {
    case 'onReady':
      return { kind: 'ready' };
    case 'onStateChange': {
      const state = finite(info);
      return state === null ? null : { kind: 'state', state };
    }
    case 'onError': {
      const code = finite(info);
      return code === null ? null : { kind: 'error', code };
    }
    case 'initialDelivery':
    case 'infoDelivery': {
      if (typeof info !== 'object' || info === null) return null;
      const values = info as { currentTime?: unknown; duration?: unknown; playerState?: unknown };
      const progress = { currentTime: finite(values.currentTime), duration: finite(values.duration), state: finite(values.playerState) };
      return progress.currentTime === null && progress.duration === null && progress.state === null ? null : { kind: 'progress', ...progress };
    }
    default:
      return null;
  }
}

/** 100: removed or private; 101 and 150: the owner does not allow embedding; everything else: the player failed. */
export type PlayerFailure = 'unavailable' | 'embedBlocked' | 'failed';

export function playerFailure(code: number): PlayerFailure {
  if (code === 100) return 'unavailable';
  if (code === 101 || code === 150) return 'embedBlocked';
  return 'failed';
}

export function reachedWatched(currentTime: number, duration: number): boolean {
  return duration > 0 && currentTime / duration >= watchedShare;
}

export function storablePosition(seconds: number): number {
  return Math.min(maxPositionSeconds, Math.max(0, Math.floor(seconds)));
}
