import { isVideoSource, type VideoSource } from './model';

const text = (value: unknown, max: number) => (typeof value === 'string' && value !== '' && value.length <= max ? value : undefined);

/** Search of `/account/youtube` after the Google consent (D164): `linkError` = error code when linking failed. */
export interface YouTubeAccountSearch {
  readonly linkError?: string | undefined;
}

export function parseYouTubeAccountSearch(search: Record<string, unknown>): YouTubeAccountSearch {
  const linkError = text(search['linkError'], 100);
  return linkError === undefined ? {} : { linkError };
}

/**
 * Search of `/youtube/$libraryId/watch/$videoId`: `from` = the list the video was opened from (next video after the
 * end), `position` = its entry in a playlist, `autoplay` = started by the countdown of the previous video.
 */
export interface YouTubeWatchSearch {
  readonly from?: string | undefined;
  readonly position?: number | undefined;
  readonly autoplay?: number | undefined;
}

const count = (value: unknown, max: number) => {
  const number = typeof value === 'string' ? Number(value) : value;
  return typeof number === 'number' && Number.isInteger(number) && number >= 0 && number <= max ? number : undefined;
};

export function parseYouTubeWatchSearch(search: Record<string, unknown>): YouTubeWatchSearch {
  const from = text(search['from'], 80);
  const position = count(search['position'], 100_000);
  const autoplay = count(search['autoplay'], 1);
  return {
    ...(from !== undefined && isVideoSource(from) ? { from } : {}),
    ...(position === undefined ? {} : { position }),
    ...(autoplay === 1 ? { autoplay } : {}),
  };
}

export function videoSource(search: YouTubeWatchSearch): VideoSource | undefined {
  return search.from === undefined ? undefined : { from: search.from, ...(search.position === undefined ? {} : { position: search.position }) };
}
