import { Link } from '@tanstack/react-router';
import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { watchedPercent } from '../ui/format';
import { Image } from '../ui/Image';
import { useItemDetail } from '../ui/itemDetail';
import type { ItemCard, ItemDetail, ItemImage } from '../ui/items';
import { formatRuntime, imageOf } from '../item/detail/format';
import { PosterCard, cardSubtitle } from '../ui/PosterCard';
import { filterFresh, freshFilters, remainingMinutes, type FreshFilter } from './home';
import { HubRow } from './HomeHubs';
import './browse.css';

const playable = (card: Pick<ItemCard, 'kind'>) => card.kind === 'movie' || card.kind === 'episode';

function imageOfKinds(detail: ItemDetail | undefined, first: ItemImage['kind'], second: ItemImage['kind']) {
  return imageOf(detail?.images, first) ?? imageOf(detail?.images, second);
}

/** Große Bühne mit dem neuesten Film oder der neuesten Serie (Erscheinungsbild `homeHero`). */
export function HomeStage({ card }: { readonly card: ItemCard }) {
  const { t } = useTranslation();
  const detail = useItemDetail(card.id).data;
  const backdrop = imageOfKinds(detail, 'backdrop', 'thumb');
  const meta = [
    ...(detail?.genres ?? []).slice(0, 2),
    card.year === null ? null : String(card.year),
    formatRuntime(t, detail?.runtimeSeconds),
    detail?.contentRating ?? null,
  ].filter((x): x is string => x !== null && x !== '');
  return (
    <section className="stage" aria-labelledby="stage-title">
      {backdrop !== null && <Image image={backdrop} alt="" ratio="backdrop" sizes="100vw" className="stage-image" />}
      <div className="stage-body">
        <p className="stage-eyebrow">{t('home.stageEyebrow')}</p>
        <h2 id="stage-title" className="stage-title">
          {card.title}
        </h2>
        {detail?.summary != null && detail.summary !== '' && <p className="stage-summary">{detail.summary}</p>}
        {meta.length > 0 && <p className="stage-meta">{meta.join(' · ')}</p>}
      </div>
      <div className="stage-actions">
        {playable(card) && (
          <Link to="/play/$id" params={{ id: card.id }} className="button primary large">
            <svg aria-hidden="true" width="16" height="16" viewBox="0 0 16 16">
              <path d="M4 2l10 6-10 6z" fill="currentColor" />
            </svg>
            {t('home.play')}
          </Link>
        )}
        <Link to="/item/$id" params={{ id: card.id }} className="button large">
          {t('home.details')}
        </Link>
      </div>
    </section>
  );
}

function Remaining({ card }: { readonly card: ItemCard }) {
  const { t } = useTranslation();
  const minutes = remainingMinutes(card.userState.positionTicks, card.runtimeSeconds);
  const subtitle = card.kind === 'episode' ? cardSubtitle(card) : null;
  const parts = [subtitle, minutes === null ? null : t('home.remaining', { count: minutes })].filter((x) => x !== null);
  return parts.length === 0 ? null : <span className="continue-meta">{parts.join(' · ')}</span>;
}

function Progress({ card }: { readonly card: ItemCard }) {
  const { t } = useTranslation();
  const percent = watchedPercent(card.userState.positionTicks, card.runtimeSeconds);
  return percent === null ? null : <progress className="continue-progress" max={100} value={percent} aria-label={t('cards.progress', { percent })} />;
}

function ContinueLink({ card, className, children }: { readonly card: ItemCard; readonly className: string; readonly children: ReactNode }) {
  return playable(card) ? (
    <Link to="/play/$id" params={{ id: card.id }} className={className}>
      {children}
    </Link>
  ) : (
    <Link to="/item/$id" params={{ id: card.id }} className={className}>
      {children}
    </Link>
  );
}

function ContinueFeature({ card }: { readonly card: ItemCard }) {
  const { t } = useTranslation();
  const detail = useItemDetail(card.id).data;
  const still = imageOfKinds(detail, 'thumb', 'backdrop');
  const title = card.kind === 'episode' && card.showTitle !== null ? card.showTitle : card.title;
  return (
    <li className="continue-feature">
      <ContinueLink card={card} className="continue-feature-link">
        {still !== null && <Image image={still} alt="" ratio="backdrop" sizes="(min-width: 60rem) 50vw, 100vw" className="continue-still" />}
        <span className="continue-badge">{t('browse.hubs.continue-watching')}</span>
        <span className="continue-feature-body">
          <span className="continue-feature-title">{title}</span>
          <Remaining card={card} />
          <Progress card={card} />
        </span>
      </ContinueLink>
    </li>
  );
}

function ContinueRow({ card }: { readonly card: ItemCard }) {
  return (
    <li className="continue-row">
      <ContinueLink card={card} className="continue-row-link">
        <Image image={card.poster} alt="" sizes="4rem" className="continue-thumb" />
        <span className="continue-row-body">
          <span className="continue-row-title">{card.kind === 'episode' && card.showTitle !== null ? card.showTitle : card.title}</span>
          <Remaining card={card} />
          <Progress card={card} />
        </span>
      </ContinueLink>
    </li>
  );
}

/** Weiterschauen: das jüngste groß, drei daneben, weitere als Reihe darunter. */
export function ContinueWatching({ cards }: { readonly cards: readonly ItemCard[] }) {
  const { t } = useTranslation();
  const [first, ...rest] = cards;
  if (first === undefined) return null;
  const side = rest.slice(0, 3);
  const more = rest.slice(3);
  return (
    <section className="continue" aria-labelledby="continue-title">
      <h2 id="continue-title" className="sr-only">
        {t('browse.hubs.continue-watching')}
      </h2>
      <ul className="continue-grid">
        <ContinueFeature card={first} />
        {side.map((card) => (
          <ContinueRow key={card.id} card={card} />
        ))}
      </ul>
      {more.length > 0 && <HubRow hub={{ key: 'continue-more', libraryId: null, items: more }} title={t('home.continueMore')} />}
    </section>
  );
}

/** „Frisch eingeräumt“: das Neueste aller Bibliotheken als Raster, Filter nach Art, wenn beide vorkommen. */
export function FreshShelf({ cards }: { readonly cards: readonly ItemCard[] }) {
  const { t } = useTranslation();
  const [filter, setFilter] = useState<FreshFilter>('all');
  if (cards.length === 0) return null;
  const filters = freshFilters(cards);
  const shown = filterFresh(cards, filters.includes(filter) ? filter : 'all');
  return (
    <section className="fresh" aria-labelledby="fresh-title">
      <div className="section-head">
        <h2 id="fresh-title">{t('home.fresh')}</h2>
        {filters.length > 0 && (
          <div role="group" aria-label={t('home.filterLabel')} className="segmented">
            {filters.map((f) => (
              <button
                key={f}
                type="button"
                aria-pressed={filter === f}
                onClick={() => {
                  setFilter(f);
                }}
              >
                {t(`home.filter.${f}`)}
              </button>
            ))}
          </div>
        )}
      </div>
      <ul className="fresh-grid" aria-labelledby="fresh-title">
        {shown.map((card) => (
          <li key={card.id}>
            <PosterCard card={card} />
          </li>
        ))}
      </ul>
    </section>
  );
}
