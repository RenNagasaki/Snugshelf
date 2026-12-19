import type { components } from '../api/schema.gen';
import { imageUrl } from '../ui/items';

export type SubtitleInfo = components['schemas']['SubtitleInfo'];

/** The part of a JASSUB instance the player uses. Vitest gets a fake through `AssLoader` (jsdom has no WebAssembly canvas). */
export interface AssInstance {
  readonly ready: Promise<void>;
  destroy(): Promise<void>;
}

export interface AssOptions {
  readonly video: HTMLVideoElement;
  readonly canvas: HTMLCanvasElement;
  readonly subContent: string;
  /** Lower-case is not required, JASSUB normalizes the keys; loaded only when libass asks for the family. */
  readonly availableFonts: Record<string, string>;
  readonly fonts: string[];
  readonly queryFonts: false;
}

export interface AssModule {
  create(options: AssOptions): AssInstance;
}

export type AssLoader = () => Promise<AssModule>;

/**
 * Loads JASSUB only when a typeset track is shown (own chunk, only the page of the player). Its worker starts from
 * `assWorker.ts`, so that the 2D fallback works where WebGL contexts are lost.
 */
export const loadAss: AssLoader = async () => {
  const [{ default: JASSUB }, { default: workerUrl }] = await Promise.all([import('jassub'), import('./assWorker.ts?worker&url')]);
  return { create: (options) => new JASSUB({ ...options, workerUrl }) };
};

/** What JASSUB needs: WebAssembly, a worker and a canvas that can be handed to the worker. */
export function supportsAss(): boolean {
  return (
    typeof WebAssembly === 'object' &&
    typeof Worker === 'function' &&
    typeof OffscreenCanvas === 'function' &&
    typeof HTMLCanvasElement === 'function' &&
    typeof HTMLCanvasElement.prototype.transferControlToOffscreen === 'function'
  );
}

/** Absolute URL of a relative API link, so that the worker resolves it the same way as the page. */
export function absoluteUrl(baseUrl: string, url: string): string {
  return new URL(imageUrl(baseUrl, url), document.baseURI).href;
}

/** Named fonts go to `availableFonts` (each family name, the first font wins), unnamed ones are loaded up front. */
export function fontOptions(info: SubtitleInfo, resolve: (url: string) => string): Pick<AssOptions, 'availableFonts' | 'fonts'> {
  const availableFonts: Record<string, string> = {};
  const fonts: string[] = [];
  for (const font of info.fonts) {
    const url = resolve(font.url);
    if (font.names.length === 0) fonts.push(url);
    for (const name of font.names) {
      const key = name.trim().toLowerCase();
      if (key !== '' && !(key in availableFonts)) availableFonts[key] = url;
    }
  }
  return { availableFonts, fonts };
}

async function fetchOk(url: string): Promise<Response | null> {
  try {
    const response = await fetch(url);
    return response.ok ? response : null;
  } catch {
    return null;
  }
}

async function fetchInfo(url: string): Promise<SubtitleInfo | null> {
  const response = await fetchOk(url);
  if (response === null) return null;
  try {
    return (await response.json()) as SubtitleInfo;
  } catch {
    return null;
  }
}

async function fetchText(url: string): Promise<string | null> {
  const response = await fetchOk(url);
  if (response === null) return null;
  try {
    return await response.text();
  } catch {
    return null;
  }
}

async function loadModule(load: AssLoader): Promise<AssModule | null> {
  try {
    return await load();
  } catch {
    return null;
  }
}

export interface AssTrack {
  readonly assUrl: string;
  readonly infoUrl: string;
}

export interface AssSession {
  /** `libass` once JASSUB is ready, `webvtt` for a track that is not typeset or after any failure. */
  readonly result: Promise<'libass' | 'webvtt'>;
  /** Stops the instance and removes its canvas; a later `ready` is ignored. */
  destroy(): void;
}

/**
 * libass for one track: `/info` on the main thread, for a typeset track the `.ass` text and JASSUB with its own canvas
 * right after the video (same offset parent, JASSUB places the canvas over the letterboxed picture).
 */
export function startAss({ video, track, baseUrl, load }: { video: HTMLVideoElement; track: AssTrack; baseUrl: string; load: AssLoader }): AssSession {
  let cancelled = false;
  const isCancelled = () => cancelled;
  let instance: AssInstance | null = null;
  let canvas: HTMLCanvasElement | null = null;

  const stop = () => {
    const running = instance;
    instance = null;
    canvas?.remove();
    canvas = null;
    if (running !== null) void running.destroy().catch(() => undefined);
  };

  const run = async (): Promise<'libass' | 'webvtt'> => {
    const resolve = (url: string) => absoluteUrl(baseUrl, url);
    const info = await fetchInfo(resolve(track.infoUrl));
    if (isCancelled() || info?.typeset !== true) return 'webvtt';
    const [text, module] = await Promise.all([fetchText(resolve(track.assUrl)), loadModule(load)]);
    if (isCancelled() || text === null || module === null) return 'webvtt';

    // A canvas can be transferred to a worker only once, so every instance gets a fresh one.
    const own = document.createElement('canvas');
    own.className = 'player-subtitles-ass';
    video.after(own);
    canvas = own;
    try {
      instance = module.create({ video, canvas: own, subContent: text, ...fontOptions(info, resolve), queryFonts: false });
      await instance.ready;
    } catch {
      if (!isCancelled()) stop();
      return 'webvtt';
    }
    return isCancelled() ? 'webvtt' : 'libass';
  };

  return {
    result: run(),
    destroy: () => {
      cancelled = true;
      stop();
    },
  };
}
