import { Link } from '@tanstack/react-router';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../../app/context';
import { Tag } from '../../ui/blocks';
import { imageUrl } from '../../ui/items';
import { byNumber, toInt, type ChannelSummary } from '../model';
import { ProgramText, WatchLink } from './parts';

/**
 * Refetches once the earliest shown `now` ends, so now and next move on without polling. An end already in the past
 * waits for the next event instead of looping on a stale answer.
 */
export function useNowBoundary(channels: readonly ChannelSummary[] | undefined, refetch: () => unknown): void {
  useEffect(() => {
    const ends = (channels ?? []).flatMap((c) => (c.now === null ? [] : [Date.parse(c.now.endsAt)]));
    if (ends.length === 0) return;
    const delay = Math.min(...ends) - Date.now();
    if (delay <= 0) return;
    const timer = setTimeout(() => {
      refetch();
    }, delay);
    return () => {
      clearTimeout(timer);
    };
  }, [channels, refetch]);
}

/**
 * Logo of a row: a failing image refetches the list once (signed URLs expire), a second failure hides it. The image
 * is decorative (`alt=""`), the name stands next to it.
 */
export function useLogoRetry(refetch: () => unknown) {
  const [retried, setRetried] = useState<ReadonlySet<string>>(new Set());
  const [hidden, setHidden] = useState<ReadonlySet<string>>(new Set());
  const failed = (id: string) => {
    if (retried.has(id)) {
      setHidden((set) => new Set(set).add(id));
      return;
    }
    setRetried((set) => new Set(set).add(id));
    refetch();
  };
  return { hidden, failed };
}

export function ChannelLogo({ url, onError }: { readonly url: string | null; readonly onError: () => void }) {
  const { baseUrl } = useServices();
  if (url === null) return <span className="livetv-logo livetv-logo-none" />;
  return <img key={url} className="livetv-logo" src={imageUrl(baseUrl, url)} alt="" onError={onError} />;
}

function ChannelRow({ channel, logoHidden, onLogoError }: { readonly channel: ChannelSummary; readonly logoHidden: boolean; readonly onLogoError: () => void }) {
  const { t } = useTranslation();
  const age = toInt(channel.ageRating);
  return (
    <li className="livetv-row">
      <span className="livetv-number">{toInt(channel.number)}</span>
      <ChannelLogo url={logoHidden ? null : channel.logoUrl} onError={onLogoError} />
      <div className="livetv-row-main">
        <p className="livetv-row-name">
          <WatchLink id={channel.id} name={channel.name} />
          {age !== null && <Tag>{t('livetv.age', { age })}</Tag>}
        </p>
        <dl className="livetv-now-next">
          <div>
            <dt>{t('livetv.list.now')}</dt>
            <dd>{channel.now === null ? t('livetv.list.nothingNow') : <ProgramText program={channel.now} />}</dd>
          </div>
          {channel.next !== null && (
            <div>
              <dt>{t('livetv.list.next')}</dt>
              <dd>
                <ProgramText program={channel.next} />
              </dd>
            </div>
          )}
        </dl>
      </div>
    </li>
  );
}

/** Channels sorted by number with logo, age rating, now and next; every row links to the player. */
export function ChannelList({ channels, refetch }: { readonly channels: readonly ChannelSummary[]; readonly refetch: () => unknown }) {
  const { t } = useTranslation();
  const logos = useLogoRetry(refetch);
  if (channels.length === 0) return <p className="livetv-empty">{t('livetv.empty')}</p>;
  return (
    <>
      <ul className="livetv-list" aria-label={t('livetv.channels')}>
        {byNumber(channels).map((channel) => (
          <ChannelRow
            key={channel.id}
            channel={channel}
            logoHidden={logos.hidden.has(channel.id)}
            onLogoError={() => {
              logos.failed(channel.id);
            }}
          />
        ))}
      </ul>
      <IptvHint />
    </>
  );
}

/** Points to `/devices`, where a new API key shows the M3U and XMLTV URLs for IPTV apps. */
export function IptvHint() {
  const { t } = useTranslation();
  return (
    <p className="hint">
      {t('livetv.list.iptvHint')}{' '}
      <Link to="/devices">{t('livetv.list.iptvLink')}</Link>
    </p>
  );
}
