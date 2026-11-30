import { act, cleanup, render } from '@testing-library/react';
import { useRef } from 'react';
import { afterAll, afterEach, beforeAll, describe, expect, it } from 'vitest';
import type { DecideResponse } from './playbackMachine';
import { SubtitleOverlay, type SubtitlePlacement } from './subtitles';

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

function Harness({ shown, placement }: { readonly shown: DecideResponse; readonly placement: SubtitlePlacement }) {
  const video = useRef<HTMLVideoElement>(null);
  return (
    <>
      <video ref={video}>
        <track kind="subtitles" data-stream-id="t-1" />
        <track kind="subtitles" data-stream-id="t-2" />
      </video>
      <SubtitleOverlay video={video} decision={shown} placement={placement} />
    </>
  );
}

function setup(shown = decision(), placement: SubtitlePlacement = { raised: false, offset: 0 }) {
  const view = render(<Harness shown={shown} placement={placement} />);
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
