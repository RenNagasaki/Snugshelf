import { Link } from '@tanstack/react-router';
import { useCallback, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader } from '../../ui/blocks';
import { Icon, iconLabel, iconPaths } from '../../ui/icons';
import { useDisclosure } from '../../ui/disclosure';
import { ErrorText } from '../../ui/forms';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import { useGuide } from '../api';
import { useChannelEvents } from '../events';
import { useCanManage } from './canManage';
import { ChannelLogo, useLogoRetry } from '../list/ChannelList';
import { ProgramText, useProgramTitle, WatchLink } from '../list/parts';
import { byNumber, toInt, type GuideChannel, type ProgramView } from '../model';
import {
  axisTicks,
  formatDayTime,
  formatTime,
  guideHours,
  guidePageHours,
  halfHourFloor,
  isAiring,
  minutesInto,
  placement,
  shiftWindow,
  windowMinutes,
  windowOf,
  type GuideWindow,
} from '../time';
import '../livetv.css';
import './guide.css';

const minuteMs = 60_000;

/** Positions its element through `--start` and `--span` (minutes) via CSSOM, never a `style` attribute (CSP). */
function Placed({ start, span, className, hidden, children }: { readonly start: number; readonly span: number; readonly className: string; readonly hidden?: boolean; readonly children?: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null);
  useLayoutEffect(() => {
    ref.current?.style.setProperty('--start', String(start));
    ref.current?.style.setProperty('--span', String(span));
  }, [start, span]);
  return (
    <div ref={ref} className={className} aria-hidden={hidden === true ? true : undefined}>
      {children}
    </div>
  );
}

/** A past or future program: a button with its details (Escape closes and returns the focus to the button). */
function ProgramDetails({ program, timeZone }: { readonly program: ProgramView; readonly timeZone: string | undefined }) {
  const { t, i18n } = useTranslation();
  const title = useProgramTitle();
  const { open, menuId, boxRef, toggleRef, onKeyDown, onToggle } = useDisclosure();
  return (
    <div className="livetv-program-box" ref={boxRef} onKeyDown={onKeyDown}>
      <button ref={toggleRef} type="button" className="livetv-program-button" aria-expanded={open} aria-controls={menuId} onClick={onToggle}>
        <ProgramText program={program} timeZone={timeZone} />
      </button>
      <div id={menuId} className="livetv-program-details" hidden={!open}>
        <p className="livetv-program-details-title">{title(program)}</p>
        <p>
          {t('livetv.times', {
            start: formatDayTime(program.startsAt, i18n.language, timeZone),
            end: formatTime(program.endsAt, i18n.language, timeZone),
          })}
        </p>
      </div>
    </div>
  );
}

function ProgramCell(props: {
  readonly channelId: string;
  readonly program: ProgramView;
  readonly start: number;
  readonly span: number;
  readonly now: number;
  readonly timeZone: string | undefined;
}) {
  const { t } = useTranslation();
  const { channelId, program, start, span, now, timeZone } = props;
  const airing = isAiring(program, now);
  return (
    <Placed start={start} span={span} className={airing ? 'livetv-program livetv-program-airing' : 'livetv-program'}>
      {airing ? (
        <>
          <Link to="/livetv/$id" params={{ id: channelId }} className="livetv-program-link" aria-current="true">
            <ProgramText program={program} timeZone={timeZone} />
          </Link>
          <span className="sr-only">{t('livetv.guide.onNow')}</span>
        </>
      ) : (
        <ProgramDetails program={program} timeZone={timeZone} />
      )}
    </Placed>
  );
}

function GuideRow(props: {
  readonly channel: GuideChannel;
  readonly range: GuideWindow;
  readonly now: number;
  readonly timeZone: string | undefined;
  readonly logoHidden: boolean;
  readonly onLogoError: () => void;
}) {
  const { t } = useTranslation();
  const { channel, range, now, timeZone } = props;
  const placed = channel.programs.flatMap((program) => {
    const place = placement(program, range);
    return place === null ? [] : [{ program, ...place }];
  });
  const nowAt = minutesInto(now, range);
  return (
    <li className="livetv-guide-row">
      <div className="livetv-guide-channel">
        <span className="livetv-number">{toInt(channel.number)}</span>
        <ChannelLogo url={props.logoHidden ? null : channel.logoUrl} onError={props.onLogoError} />
        <WatchLink id={channel.id} name={channel.name} className="livetv-guide-name" />
      </div>
      <div className="livetv-guide-track">
        {placed.map(({ program, start, span }) => (
          <ProgramCell key={String(program.id)} channelId={channel.id} program={program} start={start} span={span} now={now} timeZone={timeZone} />
        ))}
        {placed.length === 0 && <p className="livetv-guide-none">{range.to <= now ? t('livetv.guide.gone') : t('livetv.guide.notPlanned')}</p>}
        {nowAt !== null && <Placed start={nowAt} span={0} className="livetv-now-line" hidden />}
      </div>
    </li>
  );
}

function GuideGrid(props: { readonly channels: readonly GuideChannel[]; readonly range: GuideWindow; readonly now: number; readonly timeZone: string | undefined; readonly refetch: () => unknown }) {
  const { t, i18n } = useTranslation();
  const { channels, range, now, timeZone } = props;
  const grid = useRef<HTMLDivElement>(null);
  const logos = useLogoRetry(props.refetch);
  const minutes = windowMinutes(range);
  useLayoutEffect(() => {
    grid.current?.style.setProperty('--window', String(minutes));
  }, [minutes]);
  return (
    <div className="livetv-guide-scroll">
      <div className="livetv-guide" ref={grid}>
        <div className="livetv-guide-axis" aria-hidden="true">
          <span className="livetv-guide-corner" />
          <div className="livetv-guide-track">
            {axisTicks(range).map((at) => (
              <Placed key={at} start={(at - range.from) / minuteMs} span={30} className="livetv-tick">
                {formatTime(at, i18n.language, timeZone)}
              </Placed>
            ))}
          </div>
        </div>
        <ul className="livetv-guide-rows" aria-label={t('livetv.channels')}>
          {byNumber(channels).map((channel) => (
            <GuideRow
              key={channel.id}
              channel={channel}
              range={range}
              now={now}
              timeZone={timeZone}
              logoHidden={logos.hidden.has(channel.id)}
              onLogoError={() => {
                logos.failed(channel.id);
              }}
            />
          ))}
        </ul>
      </div>
    </div>
  );
}

/**
 * The clock of the guide: ticks every minute for the now line, and at the earliest program end after `now` it ticks
 * and refetches the window (folded groups and the airing program change there).
 */
function useGuideClock(channels: readonly GuideChannel[] | undefined, refetch: () => unknown) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const nextEnd = Math.min(...(channels ?? []).flatMap((c) => c.programs.map((p) => Date.parse(p.endsAt))).filter((end) => end > now));
    const nextMinute = now - (now % minuteMs) + minuteMs;
    const wake = Math.min(nextEnd, nextMinute);
    const timer = setTimeout(() => {
      const at = Date.now();
      setNow(at);
      // Compared with the clock, not the planned wake: a throttled background tab wakes late.
      if (at >= nextEnd) refetch();
    }, wake - now);
    return () => {
      clearTimeout(timer);
    };
  }, [channels, now, refetch]);
  return { now, setNow };
}

/**
 * Guide `/livetv/guide` (area `livetv`): one row per channel over a 6-hour window from the current local half hour,
 * programs placed by UTC; the channel and the airing program open the player, other programs show their details.
 * `timeZone` is the browser's zone unless a test sets one.
 */
export function GuidePage({ timeZone }: { readonly timeZone?: string }) {
  const { t, i18n } = useTranslation();
  useChannelEvents();
  const canManage = useCanManage();
  const [from, setFrom] = useState(() => halfHourFloor(Date.now(), timeZone).getTime());
  const range = windowOf(from, guideHours);
  const guide = useGuide(new Date(range.from).toISOString(), new Date(range.to).toISOString());
  const { refetch } = guide;
  const refetchGuide = useCallback(() => refetch({ cancelRefetch: false }), [refetch]);
  const { now, setNow } = useGuideClock(guide.data, refetchGuide);
  const page = (hours: number) => {
    setFrom(shiftWindow(range, hours).from);
  };
  return (
    <section className="livetv livetv-guide-page" data-page="livetv-guide">
      <PageHeader
        title={t('livetv.pages.guide')}
        lead={t('livetv.times', { start: formatDayTime(range.from, i18n.language, timeZone), end: formatDayTime(range.to, i18n.language, timeZone) })}
        actions={
          <div className="livetv-guide-actions">
            <div className="livetv-guide-paging" role="group" aria-label={t('livetv.guide.paging')}>
              <button type="button" onClick={() => { page(-guidePageHours); }}>
                {t('livetv.guide.earlier')}
              </button>
              <button
                type="button"
                onClick={() => {
                  const at = Date.now();
                  setNow(at);
                  setFrom(halfHourFloor(at, timeZone).getTime());
                }}
              >
                {t('livetv.guide.now')}
              </button>
              <button type="button" onClick={() => { page(guidePageHours); }}>
                {t('livetv.guide.later')}
              </button>
            </div>
            <Link to="/livetv" className="button">
              {t('livetv.guide.channelList')}
            </Link>
            {canManage && (
              <Link to="/livetv/channels" className="icon-button" {...iconLabel(t('livetv.list.manage'))}>
                <Icon d={iconPaths.sliders} />
              </Link>
            )}
          </div>
        }
      />
      {guide.isError ? (
        <ErrorText error={guide.error} />
      ) : guide.data === undefined ? (
        <Skeleton>
          <ListBones />
        </Skeleton>
      ) : guide.data.length === 0 ? (
        <p className="livetv-empty">{t('livetv.empty')}</p>
      ) : (
        <GuideGrid channels={guide.data} range={range} now={now} timeZone={timeZone} refetch={refetchGuide} />
      )}
    </section>
  );
}
