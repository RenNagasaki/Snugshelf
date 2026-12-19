import { afterEach, describe, expect, it, vi } from 'vitest';
import { absoluteUrl, fontOptions, startAss, supportsAss, type AssModule } from './assRenderer';

afterEach(() => {
  vi.unstubAllGlobals();
  Reflect.deleteProperty(HTMLCanvasElement.prototype, 'transferControlToOffscreen');
  document.body.replaceChildren();
});

const origin = window.location.origin;

function supportEverything() {
  vi.stubGlobal('OffscreenCanvas', function OffscreenCanvas() {});
  vi.stubGlobal('Worker', function Worker() {});
  Object.defineProperty(HTMLCanvasElement.prototype, 'transferControlToOffscreen', { configurable: true, value: () => ({}) });
}

describe('supportsAss', () => {
  it('is true only with WebAssembly, Worker, OffscreenCanvas and transferControlToOffscreen', () => {
    supportEverything();
    expect(supportsAss()).toBe(true);
  });

  it.each([
    ['OffscreenCanvas', () => vi.stubGlobal('OffscreenCanvas', undefined)],
    ['Worker', () => vi.stubGlobal('Worker', undefined)],
    ['WebAssembly', () => vi.stubGlobal('WebAssembly', undefined)],
    ['transferControlToOffscreen', () => Reflect.deleteProperty(HTMLCanvasElement.prototype, 'transferControlToOffscreen')],
  ])('is false without %s', (_name, remove) => {
    supportEverything();
    remove();
    expect(supportsAss()).toBe(false);
  });
});

describe('fontOptions', () => {
  it('maps every family name once (first font wins, case-insensitive) and loads unnamed fonts up front', () => {
    const options = fontOptions(
      {
        typeset: true,
        fonts: [
          { url: 'a', names: ['Comic Neue', ' ComicNeue-Bold '], size: 1 },
          { url: 'b', names: ['comic neue'], size: 1 },
          { url: 'c', names: [], size: 1 },
          { url: 'd', names: [''], size: 1 },
        ],
      },
      (url) => `abs:${url}`,
    );
    expect(options).toEqual({ availableFonts: { 'comic neue': 'abs:a', 'comicneue-bold': 'abs:a' }, fonts: ['abs:c'] });
  });

  it('an empty font list gives neither named nor unnamed fonts', () => {
    expect(fontOptions({ typeset: true, fonts: [] }, (url) => url)).toEqual({ availableFonts: {}, fonts: [] });
  });
});

describe('absoluteUrl', () => {
  it('puts the base path in front of the relative API link and resolves it against the page', () => {
    expect(absoluteUrl('/snug', 'api/v1/subtitles/x.ass?st=tok')).toBe(`${origin}/snug/api/v1/subtitles/x.ass?st=tok`);
    expect(absoluteUrl('', '/api/v1/subtitles/x/info?st=tok')).toBe(`${origin}/api/v1/subtitles/x/info?st=tok`);
  });
});

describe('startAss', () => {
  const track = { assUrl: 'api/v1/subtitles/x.ass?st=tok', infoUrl: 'api/v1/subtitles/x/info?st=tok' };

  function stubTypeset() {
    vi.stubGlobal(
      'fetch',
      vi.fn((url: string) =>
        Promise.resolve(url.includes('/info') ? new Response(JSON.stringify({ typeset: true, fonts: [] })) : new Response('[Script Info]')),
      ),
    );
  }

  it('a module that throws on creation removes its canvas and falls back to webvtt', async () => {
    stubTypeset();
    const video = document.createElement('video');
    document.body.append(video);
    const module: AssModule = {
      create: () => {
        throw new Error('transferControlToOffscreen failed');
      },
    };
    const session = startAss({ video, track, baseUrl: '', load: () => Promise.resolve(module) });
    await expect(session.result).resolves.toBe('webvtt');
    expect(document.querySelectorAll('canvas')).toHaveLength(0);
  });

  it('a failing module load falls back to webvtt without a canvas', async () => {
    stubTypeset();
    const video = document.createElement('video');
    document.body.append(video);
    const session = startAss({ video, track, baseUrl: '', load: () => Promise.reject(new Error('chunk failed')) });
    await expect(session.result).resolves.toBe('webvtt');
    expect(document.querySelectorAll('canvas')).toHaveLength(0);
  });

  it('a network error on /info falls back to webvtt without loading the module', async () => {
    vi.stubGlobal('fetch', vi.fn(() => Promise.reject(new TypeError('offline'))));
    const load = vi.fn(() => Promise.reject(new Error('not expected')));
    const session = startAss({ video: document.createElement('video'), track, baseUrl: '', load });
    await expect(session.result).resolves.toBe('webvtt');
    expect(load).not.toHaveBeenCalled();
  });

  it('destroyed before /info answers: no module load and no canvas', async () => {
    stubTypeset();
    const load = vi.fn(() => Promise.reject(new Error('not expected')));
    const video = document.createElement('video');
    document.body.append(video);
    const session = startAss({ video, track, baseUrl: '', load });
    session.destroy();
    await expect(session.result).resolves.toBe('webvtt');
    expect(load).not.toHaveBeenCalled();
    expect(document.querySelectorAll('canvas')).toHaveLength(0);
  });
});
