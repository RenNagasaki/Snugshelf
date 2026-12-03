import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { usePlaylists } from '../../playlists/api';
import { useDebounced } from '../../ui/debounce';
import { ErrorText } from '../../ui/forms';
import type { ScheduleSourceKind } from '../model';
import { cardTitle, minSearchLength, useSeasons, useSourceSearch, type ItemCard } from './sources';

type OnPick = (id: string, title: string) => void;

function Choices({ cards, onPick, title = cardTitle }: { readonly cards: readonly ItemCard[]; readonly onPick: (card: ItemCard) => void; readonly title?: (card: ItemCard) => string }) {
  const { t } = useTranslation();
  if (cards.length === 0) return <p className="hint">{t('livetv.schedule.noResults')}</p>;
  return (
    <ul className="livetv-source-results">
      {cards.map((card) => (
        <li key={card.id}>
          <button type="button" className="link" onClick={() => { onPick(card); }}>
            {t('livetv.schedule.choose', { title: title(card) })}
          </button>
          {card.year !== null && <span className="hint"> {String(card.year)}</span>}
        </li>
      ))}
    </ul>
  );
}

function Seasons({ show, onPick }: { readonly show: ItemCard; readonly onPick: OnPick }) {
  const { t } = useTranslation();
  const seasons = useSeasons(show.id);
  if (seasons.isPending) return <p className="hint">{t('livetv.schedule.loading')}</p>;
  if (seasons.isError) return <ErrorText error={seasons.error} />;
  return (
    <Choices
      cards={seasons.data.filter((c) => c.kind === 'season')}
      title={(season) => `${show.title}: ${season.title}`}
      onPick={(season) => { onPick(season.id, `${show.title}: ${season.title}`); }}
    />
  );
}

function Playlists({ onPick }: { readonly onPick: OnPick }) {
  const { t } = useTranslation();
  const playlists = usePlaylists();
  if (playlists.isPending) return <p className="hint">{t('livetv.schedule.loading')}</p>;
  if (playlists.isError) return <ErrorText error={playlists.error} />;
  if (playlists.data.length === 0) return <p className="hint">{t('livetv.schedule.noPlaylists')}</p>;
  return (
    <ul className="livetv-source-results">
      {playlists.data.map((p) => (
        <li key={p.id}>
          <button type="button" className="link" onClick={() => { onPick(p.id, p.name); }}>
            {t('livetv.schedule.choose', { title: p.name })}
          </button>
        </li>
      ))}
    </ul>
  );
}

/**
 * Source picker of an entry: movies, episodes and shows through `GET /search` (at least two characters), a season
 * through its show's children, a playlist from the caller's own playlists (offered to the channel owner only).
 */
export function SourcePicker({ kind, onPick }: { readonly kind: ScheduleSourceKind; readonly onPick: OnPick }) {
  const { t } = useTranslation();
  const id = useId();
  const [q, setQ] = useState('');
  const [show, setShow] = useState<ItemCard | null>(null);
  const debounced = useDebounced(q, 250);
  const search = useSourceSearch(debounced, kind === 'season' ? 'show' : kind);
  if (kind === 'playlist') return <Playlists onPick={onPick} />;
  if (show !== null) {
    return (
      <div className="livetv-source-picker">
        <p>
          {show.title}{' '}
          <button type="button" className="link" onClick={() => { setShow(null); }}>
            {t('livetv.schedule.otherShow')}
          </button>
        </p>
        <Seasons show={show} onPick={onPick} />
      </div>
    );
  }
  return (
    <div className="livetv-source-picker">
      <label htmlFor={id}>{t(kind === 'season' ? 'livetv.schedule.searchShow' : 'livetv.schedule.search')}</label>
      <input id={id} type="search" value={q} onChange={(e) => { setQ(e.target.value); }} />
      {debounced.trim().length < minSearchLength ? (
        <p className="hint">{t('livetv.schedule.searchHint')}</p>
      ) : search.isError ? (
        <ErrorText error={search.error} />
      ) : search.data === undefined ? (
        <p className="hint">{t('livetv.schedule.loading')}</p>
      ) : (
        <Choices
          cards={search.data}
          onPick={(card) => {
            if (kind === 'season') setShow(card);
            else onPick(card.id, cardTitle(card));
          }}
        />
      )}
    </div>
  );
}
