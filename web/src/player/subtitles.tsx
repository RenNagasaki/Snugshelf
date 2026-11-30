import { useEffect, useRef, useState, type RefObject } from 'react';
import { loadAss, startAss, supportsAss, type AssLoader } from './assRenderer';
import type { DecideResponse } from './playbackMachine';

/** Where the subtitles sit: above the control bar (`raised`, its height in `offset` px) or near the bottom edge. */
export interface SubtitlePlacement {
  readonly raised: boolean;
  readonly offset: number;
}

interface CueLike {
  readonly text?: string;
  readonly getCueAsHTML?: () => DocumentFragment;
}

/** Who draws the chosen text subtitle: libass on its canvas, the own WebVTT overlay or the browser in a native view. */
export type SubtitleRenderer = 'libass' | 'webvtt' | 'native';

/** How the overlay reaches JASSUB; tests replace both. */
export interface AssSupport {
  readonly supported: () => boolean;
  readonly load: AssLoader;
}

const defaultAss: AssSupport = { supported: supportsAss, load: loadAss };

type WebkitVideo = HTMLVideoElement & { webkitDisplayingFullscreen?: boolean };

/** Views in which the own overlay cannot be seen, so the browser draws the cues itself. */
const nativeViewEvents = ['enterpictureinpicture', 'leavepictureinpicture', 'webkitbeginfullscreen', 'webkitendfullscreen'] as const;

function inNativeView(video: WebkitVideo): boolean {
  return document.pictureInPictureElement === video || video.webkitDisplayingFullscreen === true;
}

/** The text subtitle to show: none when the server burns one in. */
export function chosenSubtitle(decision: DecideResponse | undefined): string | null {
  return decision === undefined || decision.subtitleBurned ? null : (decision.subtitleStreamId ?? null);
}

function cueNode(cue: TextTrackCue): HTMLElement {
  const line = document.createElement('span');
  line.className = 'player-subtitles-cue';
  const { getCueAsHTML, text } = cue as CueLike;
  if (typeof getCueAsHTML === 'function') line.append(getCueAsHTML.call(cue));
  else line.textContent = (text ?? '').replace(/<[^>]*>/g, '');
  return line;
}

/**
 * Text subtitles drawn by the player (D133, D134). A typeset track (`/info`) renders through libass (JASSUB) on its own
 * canvas with every `<track>` `disabled`; everything else, and every failure, goes into the WebVTT overlay
 * `div.player-subtitles` with the chosen track `hidden`. In picture-in-picture and native iOS fullscreen the chosen
 * track is `showing` instead, without libass and with the overlay hidden.
 */
export function SubtitleOverlay({
  video,
  decision,
  placement,
  baseUrl,
  onRenderer,
  ass = defaultAss,
}: {
  readonly video: RefObject<HTMLVideoElement | null>;
  readonly decision: DecideResponse | undefined;
  readonly placement: SubtitlePlacement;
  readonly baseUrl: string;
  readonly onRenderer?: (renderer: SubtitleRenderer) => void;
  readonly ass?: AssSupport;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [native, setNative] = useState(false);
  const [libassReady, setLibassReady] = useState<string | null>(null);
  const chosen = chosenSubtitle(decision);
  const chosenTrack = chosen === null ? undefined : decision?.subtitles.find((s) => s.streamId === chosen);
  const assUrl = chosenTrack?.assUrl;
  const infoUrl = chosenTrack?.infoUrl;
  const libass = !native && assUrl !== undefined && libassReady === assUrl;
  const renderer: SubtitleRenderer = native ? 'native' : libass ? 'libass' : 'webvtt';

  useEffect(() => {
    const element = video.current;
    if (element === null) return;
    const update = () => {
      setNative(inNativeView(element));
    };
    for (const type of nativeViewEvents) element.addEventListener(type, update);
    update();
    return () => {
      for (const type of nativeViewEvents) element.removeEventListener(type, update);
    };
  }, [video]);

  useEffect(() => {
    const element = video.current;
    if (element === null || assUrl === undefined || infoUrl === undefined || native || !ass.supported()) return;
    let live = true;
    const session = startAss({ video: element, track: { assUrl, infoUrl }, baseUrl, load: ass.load });
    void session.result.then((result) => {
      if (live && result === 'libass') setLibassReady(assUrl);
    });
    return () => {
      live = false;
      session.destroy();
      setLibassReady(null);
    };
  }, [video, assUrl, infoUrl, native, baseUrl, ass]);

  useEffect(() => {
    const element = video.current;
    const target = box.current;
    if (element === null || target === null) return;
    let active: TextTrack | undefined;
    for (const trackElement of element.querySelectorAll('track')) {
      const track = trackElement.track as TextTrack | undefined;
      if (track === undefined) continue;
      const isChosen = chosen !== null && trackElement.dataset.streamId === chosen;
      track.mode = isChosen && !libass ? (native ? 'showing' : 'hidden') : 'disabled';
      if (isChosen) active = track;
    }
    if (active === undefined || native || libass) {
      target.replaceChildren();
      return;
    }
    const track = active;
    const render = () => {
      target.replaceChildren(...Array.from(track.activeCues ?? [], cueNode));
    };
    track.addEventListener('cuechange', render);
    render();
    return () => {
      track.removeEventListener('cuechange', render);
      target.replaceChildren();
    };
  }, [video, decision, chosen, native, libass]);

  useEffect(() => {
    onRenderer?.(renderer);
  }, [onRenderer, renderer]);

  useEffect(() => {
    box.current?.style.setProperty('--player-subtitles-offset', `${String(placement.offset)}px`);
  }, [placement.offset]);

  return <div ref={box} className={placement.raised ? 'player-subtitles is-raised' : 'player-subtitles'} aria-live="off" hidden={native} />;
}
