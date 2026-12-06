import { Link } from '@tanstack/react-router';
import { Fragment, memo, useEffect, useId, useMemo, useRef, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { Icon } from '../ui/icons';
import { Image } from '../ui/Image';
import type { ItemImage } from '../ui/items';

export type QueueKind = 'playlist' | 'season' | 'collection' | 'programs';

export interface QueueEntry {
  readonly key: string;
  /** Episode number, playlist position or start time; null shows nothing. */
  readonly number: string | null;
  readonly title: string;
  readonly meta: string;
  /** Still of the entry; null shows none. */
  readonly image: ItemImage | null;
  readonly state: 'current' | 'past' | 'upcoming';
  /** Where picking the entry leads (`/play/$id`); null = not pickable. */
  readonly target: { readonly id: string; readonly playlist?: string } | null;
  /** Control of the entry (live: "Audio track" for editors), rendered after the entry, never inside its link. */
  readonly action?: ReactNode;
}

/** What the queue button lists: rendered generically, so a new kind needs only a source hook. */
export interface QueueSource {
  readonly kind: QueueKind;
  readonly buttonLabel: string;
  readonly eyebrow: string;
  readonly name: string;
  readonly sub: string;
  readonly entries: readonly QueueEntry[];
  readonly actions: readonly ReactNode[];
  readonly error?: string;
}

export const queueCloseIcon = 'M6 6l12 12M18 6L6 18';

/** The queue card of a page: the queue button focuses it in page view (no overlay there). */
export interface QueueCardTarget {
  readonly id: string;
  readonly ref: RefObject<HTMLElement | null>;
}

export function useQueueCard(): QueueCardTarget {
  const id = useId();
  const ref = useRef<HTMLElement>(null);
  return useMemo(() => ({ id: `${id}-queue-card`, ref }), [id]);
}

export function focusQueueCard(card: QueueCardTarget): void {
  const element = card.ref.current;
  if (element === null) return;
  element.focus({ preventScroll: true });
  // jsdom has no scrollIntoView.
  if (typeof element.scrollIntoView === 'function') element.scrollIntoView({ block: 'nearest' });
}

const EntryContent = ({ entry }: { readonly entry: QueueEntry }) => (
  <>
    {entry.image !== null && (
      <span className="player-queue-still">
        <Image image={entry.image} alt="" ratio="thumb" sizes="6rem" fallbackTitle={entry.title} />
      </span>
    )}
    <span className="player-queue-title">
      {entry.number !== null && <span className="player-queue-number">{entry.number}</span>}
      {entry.title}
    </span>
    {entry.meta !== '' && <span className="player-queue-meta">{entry.meta}</span>}
  </>
);

/** Rows of a queue; memoized so a parent that re-renders every second leaves them alone. */
const QueueList = memo(function QueueList({ entries, onPick }: { readonly entries: readonly QueueEntry[]; readonly onPick: (() => void) | undefined }) {
  const listRef = useRef<HTMLOListElement>(null);
  const currentRef = useRef<HTMLLIElement>(null);
  const currentKey = entries.find((e) => e.state === 'current')?.key ?? null;

  useEffect(() => {
    const list = listRef.current;
    const current = currentRef.current;
    if (list === null || current === null || currentKey === null) return;
    // Scrolls the list only; scrollIntoView would also scroll the page to a card below the fold.
    list.scrollTop = Math.max(0, current.offsetTop - (list.clientHeight - current.offsetHeight) / 2);
  }, [currentKey]);

  // Without a link inside, keyboard users could not scroll the list (axe scrollable-region-focusable).
  const focusable = entries.length > 0 && entries.every((e) => e.target === null) ? { tabIndex: 0 } : {};

  return (
    <ol className="player-queue-list" ref={listRef} {...focusable}>
      {entries.map((entry) => (
        <li
          key={entry.key}
          ref={entry.state === 'current' ? currentRef : undefined}
          className={`player-queue-entry is-${entry.state}${entry.action === undefined ? '' : ' has-action'}`}
          {...(entry.state === 'current' ? { 'aria-current': 'true' as const } : {})}
        >
          {entry.target === null ? (
            <div className="player-queue-item">
              <EntryContent entry={entry} />
            </div>
          ) : (
            <Link
              to="/play/$id"
              params={{ id: entry.target.id }}
              search={entry.target.playlist === undefined ? {} : { playlist: entry.target.playlist }}
              className="player-queue-item"
              onClick={onPick}
            >
              <EntryContent entry={entry} />
            </Link>
          )}
          {entry.action !== undefined && <div className="player-queue-action">{entry.action}</div>}
        </li>
      ))}
    </ol>
  );
});

interface QueuePanelProps {
  readonly source: QueueSource;
  /** `overlay` inside the stage (window and fullscreen view), `card` next to the player (page view only). */
  readonly variant: 'overlay' | 'card';
  readonly id?: string;
  readonly onClose?: () => void;
  /** Card only: id and element the queue button focuses. */
  readonly card?: QueueCardTarget;
}

/** The list behind the queue button: playlist, season, collection or programs of a channel. */
export function QueuePanel({ source, variant, id, onClose, card }: QueuePanelProps) {
  const { t } = useTranslation();
  const label = t('player.queue.region', { label: source.buttonLabel });
  const head = (
    <div className="player-queue-head">
      <div className="player-queue-names">
        <span className="eyebrow">{source.eyebrow}</span>
        {/* A heading inside the stage would precede the page's h2 and break the heading order. */}
        {variant === 'card' ? <h3>{source.name}</h3> : <strong className="player-queue-name">{source.name}</strong>}
        {source.sub !== '' && <span className="player-queue-sub">{source.sub}</span>}
      </div>
      {variant === 'overlay' && onClose !== undefined && (
        <button type="button" className="player-icon" aria-label={t('player.queue.close')} title={t('player.queue.close')} onClick={onClose}>
          <Icon d={queueCloseIcon} />
        </button>
      )}
    </div>
  );
  const body = (
    <>
      {head}
      {source.actions.length > 0 && (
        <div className="player-queue-actions">
          {source.actions.map((action, index) => (
            <Fragment key={index}>{action}</Fragment>
          ))}
        </div>
      )}
      {source.error !== undefined && <p className="player-queue-error">{source.error}</p>}
      <QueueList entries={source.entries} onPick={variant === 'overlay' ? onClose : undefined} />
    </>
  );
  if (variant === 'card')
    return (
      <aside className="card player-queue-card" aria-label={label} id={card?.id} ref={card?.ref} tabIndex={card === undefined ? undefined : -1}>
        {body}
      </aside>
    );
  return (
    <div className="player-queue" id={id} role="region" aria-label={label}>
      {body}
    </div>
  );
}
