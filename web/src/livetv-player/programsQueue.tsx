import { useEffect, useMemo, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useGuide } from '../livetv/api';
import { AudioPinAction } from '../livetv/audio/AudioPinAction';
import type { ProgramView } from '../livetv/model';
import { formatTime } from '../livetv/time';
import type { QueueEntry, QueueSource } from '../player/queue';
import type { LiveEngine } from './engine';
import { programTitle } from './programTitle';
import { IconButton } from '../ui/IconButton';

const hourMs = 3_600_000;
/** Interval of the check whether the shown time crossed a program boundary or the window moved. */
export const programsTickMs = 1000;

/** Guide window of the programs list: from the full hour 2 h before to the full hour 6 h or more after `nowMs`. */
export function programsWindow(nowMs: number): { readonly from: string; readonly to: string } {
  const hour = Math.floor(nowMs / hourMs) * hourMs;
  return { from: new Date(hour - 2 * hourMs).toISOString(), to: new Date(hour + 7 * hourMs).toISOString() };
}

/**
 * Where the shown time stands in the sorted programs: the index of the first program that has not ended and whether
 * it is running. Only a change of this re-renders the list.
 */
export function shownMarker(programs: readonly ProgramView[], shownMs: number): string {
  const index = programs.findIndex((p) => Date.parse(p.endsAt) > shownMs);
  if (index < 0) return `${String(programs.length)}:0`;
  const running = Date.parse(programs[index]?.startsAt ?? '') <= shownMs;
  return `${String(index)}:${running ? '1' : '0'}`;
}

function stateOf(index: number, marker: string): QueueEntry['state'] {
  const [first = '0', running = '0'] = marker.split(':');
  const firstOpen = Number(first);
  if (index < firstOpen) return 'past';
  return index === firstOpen && running === '1' ? 'current' : 'upcoming';
}

const noPrograms: readonly ProgramView[] = [];

/**
 * The channel's guide groups around the live position for the queue button (kind `programs`): start time as the
 * number, not pickable; "From the start" only where the engine can seek. `canEdit` (the channel's) adds the
 * "Audio track" action to every program with an item.
 */
export function useProgramsQueue(channelId: string, engine: LiveEngine | null, serverNow: () => number, canEdit = false): QueueSource {
  const { t, i18n } = useTranslation();
  const [hour, setHour] = useState(() => Math.floor(serverNow() / hourMs));
  const span = programsWindow(hour * hourMs);
  const channelIds = useMemo(() => [channelId], [channelId]);
  const guide = useGuide(span.from, span.to, channelIds);
  const channel = guide.data?.find((c) => c.id === channelId);
  const programs = useMemo(
    () => (channel === undefined ? noPrograms : [...channel.programs].sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt))),
    [channel],
  );

  const shown = () => engine?.shownAt()?.getTime() ?? serverNow();
  const [marked, setMarked] = useState(() => ({ programs, marker: shownMarker(programs, shown()) }));
  const marker = marked.programs === programs ? marked.marker : shownMarker(programs, shown());
  if (marked.programs !== programs) setMarked({ programs, marker });

  const programsRef = useRef(programs);
  useEffect(() => {
    programsRef.current = programs;
  }, [programs]);
  useEffect(() => {
    const timer = setInterval(() => {
      const list = programsRef.current;
      setHour(Math.floor(serverNow() / hourMs));
      const next = shownMarker(list, engine?.shownAt()?.getTime() ?? serverNow());
      setMarked((m) => (m.programs === list && m.marker === next ? m : { programs: list, marker: next }));
    }, programsTickMs);
    return () => {
      clearInterval(timer);
    };
  }, [engine, serverNow]);

  const language = i18n.language;
  const entries = useMemo<readonly QueueEntry[]>(
    () =>
      programs.map((program, index) => {
        const state = stateOf(index, marker);
        const end = formatTime(program.endsAt, language);
        const title = programTitle(t, program);
        return {
          key: String(program.id),
          number: formatTime(program.startsAt, language),
          title,
          meta: state === 'past' ? t('livetvPlayer.programs.over') : t(state === 'current' ? 'livetvPlayer.programs.running' : 'livetvPlayer.programs.until', { end }),
          image: null,
          state,
          target: null,
          ...(canEdit && program.itemId !== null ? { action: <AudioPinAction channelId={channelId} itemId={program.itemId} title={title} /> } : {}),
        };
      }),
    [programs, marker, language, t, canEdit, channelId],
  );

  const range = engine?.canSeek === true ? engine : null;
  return {
    kind: 'programs',
    buttonLabel: t('livetvPlayer.programs.button'),
    eyebrow: t('livetvPlayer.programs.eyebrow'),
    name: channel?.name ?? '',
    sub: channel === undefined ? '' : t('livetvPlayer.programs.count', { count: programs.length }),
    entries,
    actions:
      range === null
        ? []
        : [
            <IconButton
              icon="start"
              label={t('livetvPlayer.programs.fromStart')}
              key="from-start"
              onClick={() => {
                const seekable = range.seekRange();
                if (seekable !== null) void range.seekTo(seekable.start);
              }}
            />,
          ],
    ...(guide.isError ? { error: t('livetvPlayer.programs.error') } : {}),
  };
}
