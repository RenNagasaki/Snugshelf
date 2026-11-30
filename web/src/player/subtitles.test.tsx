import { act, cleanup, render, waitFor } from '@testing-library/react';
import { useRef, useState } from 'react';
import { afterAll, afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import type { AssInstance, AssModule, AssOptions, SubtitleInfo } from './assRenderer';
import type { DecideResponse } from './playbackMachine';
import { SubtitleOverlay, type AssSupport, type SubtitlePlacement, type SubtitleRenderer } from './subtitles';

/** jsdom has no `TextTrack`: every `<track>` gets a fake with `mode`, `activeCues` and `cuechange`. */
class FakeTrack extends EventTarget {
  mode: TextTrackMode = 'disabled';
  activeCues: unknown[] = [];
  show(cues: unknown[]) {
    this.activeCues = cues;
    this.dispatchEvent(new Event('cuechange'));
  }
}

const fakes = new WeakMap<Element, FakeTrack>();
const fakeOf = (element: Element): FakeTrack => {
  let fake = fakes.get(element);
  if (fake === undefined) {
    fake = new FakeTrack();
    fakes.set(element, fake);
  }
  return fake;
};

beforeAll(() => {
  Object.defineProperty(HTMLTrackElement.prototype, 'track', {
    configurable: true,
    get(this: HTMLTrackElement) {
      return fakeOf(this);
    },
  });
});

afterAll(() => {
  Reflect.deleteProperty(HTMLTrackElement.prototype, 'track');
});

afterEach(() => {
  cleanup();
  Reflect.deleteProperty(document, 'pictureInPictureElement');
  vi.unstubAllGlobals();
});

const htmlCue = (tag: string, text: string) => ({
  text: `<${tag}>${text}</${tag}>`,
  getCueAsHTML: () => {
    const fragment = document.createDocumentFragment();
    const element = document.createElement(tag);
    element.textContent = text;
    fragment.append(element);
    return fragment;
  },
});

function decision(overrides: Partial<DecideResponse> = {}): DecideResponse {
  return {
    sessionId: 's-1',
    mode: 'directPlay',
    reasons: [],
    streamUrl: 'api/v1/files/f-1?st=a',
    subtitles: [],
    startPositionTicks: 0,
    audioTracks: [],
    subtitleTracks: [],
    audioStreamId: null,
    subtitleStreamId: 't-1',
    subtitleBurned: false,
    ...overrides,
  };
}

const noAss: AssSupport = {
  supported: () => false,
  load: () => Promise.reject(new Error('not expected')),
};

function Harness({
  shown,
  placement,
  ass = noAss,
  baseUrl = '',
}: {
  readonly shown: DecideResponse;
  readonly placement: SubtitlePlacement;
  readonly ass?: AssSupport;
  readonly baseUrl?: string;
}) {
  const video = useRef<HTMLVideoElement>(null);
  const [renderer, setRenderer] = useState<SubtitleRenderer | 'unset'>('unset');
  return (
    <div className="stage" data-subtitle-renderer={renderer}>
      <video ref={video}>
        <track kind="subtitles" data-stream-id="t-1" />
        <track kind="subtitles" data-stream-id="t-2" />
      </video>
      <SubtitleOverlay video={video} decision={shown} placement={placement} baseUrl={baseUrl} onRenderer={setRenderer} ass={ass} />
    </div>
  );
}

function setup(shown = decision(), placement: SubtitlePlacement = { raised: false, offset: 0 }, ass: AssSupport = noAss, baseUrl = '') {
  const view = render(<Harness shown={shown} placement={placement} ass={ass} baseUrl={baseUrl} />);
  const [first, second] = [...document.querySelectorAll('track')].map(fakeOf);
  const overlay = document.querySelector<HTMLElement>('.player-subtitles');
  if (first === undefined || second === undefined || overlay === null) throw new Error('not rendered');
  return { view, first, second, overlay, video: document.querySelector('video') as HTMLVideoElement };
}

const cues = (overlay: HTMLElement) => [...overlay.querySelectorAll('.player-subtitles-cue')].map((c) => c.innerHTML);

describe('SubtitleOverlay', () => {
  it('draws the active cues of the chosen track only, every track hidden or disabled, never showing', () => {
    const { first, second, overlay } = setup();
    expect([first.mode, second.mode]).toEqual(['hidden', 'disabled']);
    act(() => {
      second.show([{ text: 'Other track' }]);
    });
    expect(cues(overlay)).toEqual([]);
    act(() => {
      first.show([htmlCue('i', 'Hello'), { text: 'Line one\nLine two' }]);
    });
    expect(cues(overlay)).toEqual(['<i>Hello</i>', 'Line one\nLine two']);
    expect(overlay.getAttribute('aria-live')).toBe('off');
    act(() => {
      first.show([]);
    });
    expect(overlay.childElementCount).toBe(0);
  });

  it('a cue without getCueAsHTML is set as text, its markup never becomes HTML', () => {
    const { first, overlay } = setup();
    act(() => {
      first.show([{ text: '<b>Bold</b> <img src=x onerror=alert(1)>end' }]);
    });
    expect(overlay.querySelector('b, img')).toBeNull();
    expect(overlay.textContent).toBe('Bold end');
  });

  it('a burned-in or switched-off subtitle disables every track and draws nothing', () => {
    const burned = setup(decision({ subtitleBurned: true }));
    expect([burned.first.mode, burned.second.mode]).toEqual(['disabled', 'disabled']);
    act(() => {
      burned.first.show([{ text: 'Burned' }]);
    });
    expect(burned.overlay.childElementCount).toBe(0);
    cleanup();

    const off = setup(decision({ subtitleStreamId: null }));
    expect([off.first.mode, off.second.mode]).toEqual(['disabled', 'disabled']);
  });

  it('switching to another track moves the overlay to its cues', () => {
    const { view, first, second, overlay } = setup();
    view.rerender(<Harness shown={decision({ subtitleStreamId: 't-2' })} placement={{ raised: false, offset: 0 }} />);
    expect([first.mode, second.mode]).toEqual(['disabled', 'hidden']);
    act(() => {
      first.show([{ text: 'Old' }]);
    });
    expect(overlay.childElementCount).toBe(0);
    act(() => {
      second.show([{ text: 'New' }]);
    });
    expect(overlay.textContent).toBe('New');
  });

  it('picture-in-picture: the chosen track is showing and the overlay hidden, afterwards back to the overlay', () => {
    const { first, overlay, video } = setup();
    act(() => {
      first.show([{ text: 'Hello' }]);
    });
    Object.defineProperty(document, 'pictureInPictureElement', { configurable: true, value: video });
    act(() => {
      video.dispatchEvent(new Event('enterpictureinpicture'));
    });
    expect(first.mode).toBe('showing');
    expect(overlay.hidden).toBe(true);
    expect(overlay.childElementCount).toBe(0);

    Object.defineProperty(document, 'pictureInPictureElement', { configurable: true, value: null });
    act(() => {
      video.dispatchEvent(new Event('leavepictureinpicture'));
    });
    expect(first.mode).toBe('hidden');
    expect(overlay.hidden).toBe(false);
    expect(overlay.textContent).toBe('Hello');
  });

  it('native iOS fullscreen: the chosen track is showing until webkitendfullscreen', () => {
    const { first, overlay, video } = setup();
    let fullscreen = true;
    Object.defineProperty(video, 'webkitDisplayingFullscreen', { configurable: true, get: () => fullscreen });
    act(() => {
      video.dispatchEvent(new Event('webkitbeginfullscreen'));
    });
    expect(first.mode).toBe('showing');
    expect(overlay.hidden).toBe(true);
    fullscreen = false;
    act(() => {
      video.dispatchEvent(new Event('webkitendfullscreen'));
    });
    expect(first.mode).toBe('hidden');
    expect(overlay.hidden).toBe(false);
  });

  it('placement: raised above the bar with its height as offset, otherwise at the bottom', () => {
    const { view, overlay } = setup(decision(), { raised: true, offset: 96 });
    expect(overlay.className).toBe('player-subtitles is-raised');
    expect(overlay.style.getPropertyValue('--player-subtitles-offset')).toBe('96px');
    view.rerender(<Harness shown={decision()} placement={{ raised: false, offset: 96 }} />);
    expect(overlay.className).toBe('player-subtitles');
  });
});

interface Deferred {
  readonly promise: Promise<void>;
  resolve: (value: undefined) => void;
  reject: (reason: Error) => void;
}

function deferred(): Deferred {
  const result: Partial<Deferred> = {};
  const promise = new Promise<void>((resolve, reject) => {
    result.resolve = resolve;
    result.reject = reject;
  });
  return { promise, resolve: result.resolve ?? (() => undefined), reject: result.reject ?? (() => undefined) };
}

/** Fake JASSUB: every instance records its options; `ready` and `destroy` are controlled by the test. */
function fakeAss() {
  const instances: { options: AssOptions; settle: Deferred; destroy: ReturnType<typeof vi.fn> }[] = [];
  const module: AssModule = {
    create(options) {
      const settle = deferred();
      const ready = settle.promise;
      const destroy = vi.fn(() => Promise.resolve());
      instances.push({ options, settle, destroy });
      const instance: AssInstance = { ready, destroy };
      return instance;
    },
  };
  const load = vi.fn(() => Promise.resolve(module));
  return { ass: { supported: () => true, load } satisfies AssSupport, load, instances };
}

const typesetInfo: SubtitleInfo = {
  typeset: true,
  fonts: [
    { url: 'api/v1/subtitles/t-1/fonts/aa?st=tok', names: ['Comic Neue', 'ComicNeue-Bold'], size: 100 },
    { url: 'api/v1/subtitles/t-1/fonts/bb?st=tok', names: [], size: 50 },
  ],
};

/** Origin of the jsdom page; the player resolves every API link against `document.baseURI`. */
const origin = window.location.origin;

const assText = '[Script Info]\nPlayResX: 1920\n';

/** Stubbed `fetch`: answers per path (without the origin), everything else 404; records every requested URL. */
function stubFetch(answers: Record<string, { status?: number; body: string }>) {
  const requested: string[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn((input: string) => {
      requested.push(input);
      const path = input.startsWith(origin) ? input.slice(origin.length) : input;
      const answer = answers[path];
      return Promise.resolve(answer === undefined ? new Response('', { status: 404 }) : new Response(answer.body, { status: answer.status ?? 200 }));
    }),
  );
  return requested;
}

function textTrack(id: string, token = 'tok') {
  return {
    streamId: id,
    language: 'en',
    url: `api/v1/subtitles/${id}.vtt?st=${token}`,
    forced: false,
    assUrl: `api/v1/subtitles/${id}.ass?st=${token}`,
    infoUrl: `api/v1/subtitles/${id}/info?st=${token}`,
  };
}

const withTracks = (overrides: Partial<DecideResponse> = {}) => decision({ subtitles: [textTrack('t-1'), textTrack('t-2')], ...overrides });
const rendererOf = () => document.querySelector('.stage')?.getAttribute('data-subtitle-renderer');
const canvases = () => [...document.querySelectorAll('canvas.player-subtitles-ass')];

describe('SubtitleOverlay with libass', () => {
  it('typeset track: JASSUB once with the .ass text, its own canvas and the fonts of /info, tracks disabled, renderer libass after ready', async () => {
    stubFetch({
      '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
      '/api/v1/subtitles/t-1.ass?st=tok': { body: assText },
    });
    const fake = fakeAss();
    const { first, second, overlay, video } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    const [instance] = fake.instances;
    if (instance === undefined) throw new Error('no instance');
    expect(instance.options.subContent).toBe(assText);
    expect(instance.options.video).toBe(video);
    expect(instance.options.canvas.className).toBe('player-subtitles-ass');
    expect(video.nextElementSibling).toBe(instance.options.canvas);
    expect(instance.options.availableFonts).toEqual({
      'comic neue': `${origin}/api/v1/subtitles/t-1/fonts/aa?st=tok`,
      'comicneue-bold': `${origin}/api/v1/subtitles/t-1/fonts/aa?st=tok`,
    });
    expect(instance.options.fonts).toEqual([`${origin}/api/v1/subtitles/t-1/fonts/bb?st=tok`]);
    expect(instance.options.queryFonts).toBe(false);
    expect(rendererOf()).toBe('webvtt');

    await act(async () => {
      instance.settle.resolve(undefined);
      await Promise.resolve();
    });
    expect(rendererOf()).toBe('libass');
    expect([first.mode, second.mode]).toEqual(['disabled', 'disabled']);
    act(() => {
      first.show([{ text: 'Not drawn twice' }]);
    });
    expect(overlay.childElementCount).toBe(0);
    expect(fake.load).toHaveBeenCalledTimes(1);
    expect(instance.destroy).not.toHaveBeenCalled();
  });

  it('a track that is not typeset never loads JASSUB and stays in the WebVTT overlay', async () => {
    const requested = stubFetch({ '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify({ typeset: false, fonts: [] }) } });
    const fake = fakeAss();
    const { first, second, overlay } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(requested).toEqual([`${origin}/api/v1/subtitles/t-1/info?st=tok`]);
    });
    await act(async () => {
      await Promise.resolve();
    });
    expect(fake.load).not.toHaveBeenCalled();
    expect(canvases()).toHaveLength(0);
    expect([first.mode, second.mode]).toEqual(['hidden', 'disabled']);
    act(() => {
      first.show([{ text: 'Plain line' }]);
    });
    expect(overlay.textContent).toBe('Plain line');
    expect(rendererOf()).toBe('webvtt');
  });

  it.each([
    ['/info answers 404', { '/api/v1/subtitles/t-1.ass?st=tok': { body: assText } }],
    [
      '.ass answers 500',
      {
        '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
        '/api/v1/subtitles/t-1.ass?st=tok': { status: 500, body: 'error' },
      },
    ],
  ])('%s: WebVTT overlay with cues, no JASSUB instance', async (_case, answers) => {
    const requested = stubFetch(answers);
    const fake = fakeAss();
    const { first, overlay } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(requested.length).toBeGreaterThanOrEqual(1);
    });
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(fake.instances).toHaveLength(0);
    expect(canvases()).toHaveLength(0);
    expect(first.mode).toBe('hidden');
    act(() => {
      first.show([{ text: 'Fallback' }]);
    });
    expect(overlay.textContent).toBe('Fallback');
    expect(rendererOf()).toBe('webvtt');
  });

  it('ready rejects: the instance is destroyed once, its canvas removed, the WebVTT overlay shows the cues', async () => {
    stubFetch({
      '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
      '/api/v1/subtitles/t-1.ass?st=tok': { body: assText },
    });
    const fake = fakeAss();
    const { first, overlay, view } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    const [instance] = fake.instances;
    if (instance === undefined) throw new Error('no instance');
    await act(async () => {
      instance.settle.reject(new Error('libass rejected the track'));
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(instance.destroy).toHaveBeenCalledTimes(1);
    expect(canvases()).toHaveLength(0);
    expect(first.mode).toBe('hidden');
    act(() => {
      first.show([{ text: 'Fallback' }]);
    });
    expect(overlay.textContent).toBe('Fallback');
    expect(rendererOf()).toBe('webvtt');
    view.unmount();
    expect(instance.destroy).toHaveBeenCalledTimes(1);
  });

  it('no WebAssembly canvas support: WebVTT without fetching /info or loading JASSUB', () => {
    const requested = stubFetch({});
    const fake = fakeAss();
    const { first } = setup(withTracks(), undefined, { supported: () => false, load: fake.load });
    expect(requested).toEqual([]);
    expect(fake.load).not.toHaveBeenCalled();
    expect(first.mode).toBe('hidden');
    expect(rendererOf()).toBe('webvtt');
  });

  it('track change before ready: the old instance is destroyed once, only the new one renders, on a new canvas', async () => {
    const answers: Record<string, { body: string }> = {};
    for (const id of ['t-1', 't-2']) {
      answers[`/api/v1/subtitles/${id}/info?st=tok`] = { body: JSON.stringify(typesetInfo) };
      answers[`/api/v1/subtitles/${id}.ass?st=tok`] = { body: `${assText}; ${id}` };
    }
    stubFetch(answers);
    const fake = fakeAss();
    const { view, first, second } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    view.rerender(<Harness shown={withTracks({ subtitleStreamId: 't-2' })} placement={{ raised: false, offset: 0 }} ass={fake.ass} />);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(2);
    });
    const [old, current] = fake.instances;
    if (old === undefined || current === undefined) throw new Error('no instances');
    expect(old.destroy).toHaveBeenCalledTimes(1);
    expect(current.options.subContent).toBe(`${assText}; t-2`);
    expect(current.options.canvas).not.toBe(old.options.canvas);
    expect(canvases()).toEqual([current.options.canvas]);
    expect(rendererOf()).toBe('webvtt');
    expect([first.mode, second.mode]).toEqual(['disabled', 'hidden']);

    await act(async () => {
      old.settle.resolve(undefined);
      await Promise.resolve();
    });
    expect(rendererOf()).toBe('webvtt');
    expect(old.destroy).toHaveBeenCalledTimes(1);

    await act(async () => {
      current.settle.resolve(undefined);
      await Promise.resolve();
    });
    expect(rendererOf()).toBe('libass');
    expect([first.mode, second.mode]).toEqual(['disabled', 'disabled']);
    expect(current.destroy).not.toHaveBeenCalled();
    view.unmount();
    expect(current.destroy).toHaveBeenCalledTimes(1);
    expect(canvases()).toHaveLength(0);
  });

  it('new decision URLs: a new instance with the new .ass text', async () => {
    stubFetch({
      '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
      '/api/v1/subtitles/t-1.ass?st=tok': { body: 'old' },
      '/api/v1/subtitles/t-1/info?st=fresh': { body: JSON.stringify(typesetInfo) },
      '/api/v1/subtitles/t-1.ass?st=fresh': { body: 'fresh' },
    });
    const fake = fakeAss();
    const { view } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    await act(async () => {
      fake.instances[0]?.settle.resolve(undefined);
      await Promise.resolve();
    });
    expect(rendererOf()).toBe('libass');
    view.rerender(<Harness shown={decision({ subtitles: [textTrack('t-1', 'fresh')] })} placement={{ raised: false, offset: 0 }} ass={fake.ass} />);
    expect(fake.instances[0]?.destroy).toHaveBeenCalledTimes(1);
    expect(rendererOf()).toBe('webvtt');
    await waitFor(() => {
      expect(fake.instances).toHaveLength(2);
    });
    expect(fake.instances[1]?.options.subContent).toBe('fresh');
  });

  it('native view: no instance, renderer native, the chosen track showing; a running instance is destroyed', async () => {
    stubFetch({
      '/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
      '/api/v1/subtitles/t-1.ass?st=tok': { body: assText },
    });
    const fake = fakeAss();
    const { first, video } = setup(withTracks(), undefined, fake.ass);
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    await act(async () => {
      fake.instances[0]?.settle.resolve(undefined);
      await Promise.resolve();
    });
    expect(rendererOf()).toBe('libass');
    Object.defineProperty(document, 'pictureInPictureElement', { configurable: true, value: video });
    act(() => {
      video.dispatchEvent(new Event('enterpictureinpicture'));
    });
    expect(fake.instances[0]?.destroy).toHaveBeenCalledTimes(1);
    expect(canvases()).toHaveLength(0);
    expect(first.mode).toBe('showing');
    expect(rendererOf()).toBe('native');
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(fake.instances).toHaveLength(1);
  });

  it('under base /snug the .ass text and fonts come from absolute URLs below the base', async () => {
    const requested = stubFetch({
      '/snug/api/v1/subtitles/t-1/info?st=tok': { body: JSON.stringify(typesetInfo) },
      '/snug/api/v1/subtitles/t-1.ass?st=tok': { body: assText },
    });
    const fake = fakeAss();
    setup(withTracks(), undefined, fake.ass, '/snug');
    await waitFor(() => {
      expect(fake.instances).toHaveLength(1);
    });
    expect(requested).toEqual([`${origin}/snug/api/v1/subtitles/t-1/info?st=tok`, `${origin}/snug/api/v1/subtitles/t-1.ass?st=tok`]);
    expect(fake.instances[0]?.options.fonts).toEqual([`${origin}/snug/api/v1/subtitles/t-1/fonts/bb?st=tok`]);
  });
});
