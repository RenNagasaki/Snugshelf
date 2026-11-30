import { useEffect, useRef, useState, type RefObject } from 'react';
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
 * Text subtitles drawn by the player (every `<track>` stays `hidden`, never `showing`): native cue rendering sits at the
 * bottom of the video, under the own controls. The active cues of the chosen track go into `div.player-subtitles`; in
 * picture-in-picture and native iOS fullscreen the chosen track is `showing` instead and the overlay is hidden.
 */
export function SubtitleOverlay({
  video,
  decision,
  placement,
}: {
  readonly video: RefObject<HTMLVideoElement | null>;
  readonly decision: DecideResponse | undefined;
  readonly placement: SubtitlePlacement;
}) {
  const box = useRef<HTMLDivElement>(null);
  const [native, setNative] = useState(false);
  const chosen = chosenSubtitle(decision);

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
    const target = box.current;
    if (element === null || target === null) return;
    let active: TextTrack | undefined;
    for (const trackElement of element.querySelectorAll('track')) {
      const track = trackElement.track as TextTrack | undefined;
      if (track === undefined) continue;
      const isChosen = chosen !== null && trackElement.dataset.streamId === chosen;
      track.mode = isChosen ? (native ? 'showing' : 'hidden') : 'disabled';
      if (isChosen) active = track;
    }
    if (active === undefined || native) {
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
  }, [video, decision, chosen, native]);

  useEffect(() => {
    box.current?.style.setProperty('--player-subtitles-offset', `${String(placement.offset)}px`);
  }, [placement.offset]);

  return <div ref={box} className={placement.raised ? 'player-subtitles is-raised' : 'player-subtitles'} aria-live="off" hidden={native} />;
}
