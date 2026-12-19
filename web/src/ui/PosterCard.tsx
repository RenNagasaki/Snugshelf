import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useItemSlots } from '../item/slots';
import { ProgressBar } from './blocks';
import { formatDay, watchedPercent } from './format';
import { Image } from './Image';
import { PreviewFrames, usePreview } from './PreviewSlideshow';
import type { ItemCard } from './items';
import './media.css';

/** Untertitel einer Karte: Jahr, bei Episoden `S01E02`, bei Staffeln die Serie. */
export function cardSubtitle(card: ItemCard): string | null {
  const n = (x: number | string | null) => (x === null ? null : String(x).padStart(2, '0'));
  if (card.kind === 'episode') {
    const season = n(card.parentIndexNumber);
    const episode = n(card.indexNumber);
    const code = season !== null && episode !== null ? `S${season}E${episode}` : null;
    return [card.showTitle, code].filter((x) => x !== null).join(' · ') || null;
  }
  if (card.kind === 'season') return card.showTitle;
  return card.year === null ? null : String(card.year);
}

/** Marke mit sichtbarem Zeichen und Text für Screenreader. */
function Mark({ kind, symbol, label }: { readonly kind: string; readonly symbol: string; readonly label: string }) {
  return (
    <li className={`mark mark-${kind}`} title={label}>
      <span aria-hidden="true">{symbol}</span>
      <span className="sr-only">{label}</span>
    </li>
  );
}

/**
 * Karte eines Items in Rastern und Hubs (ROADMAP M2 „0c WebUI“): Poster, Titel, Untertitel und die eigenen Marken aus
 * `userState` (gesehen, Favorit, ungesehene Episoden) und den Fortschritt (`positionTicks` zu `runtimeSeconds`, nur
 * angefangen und nicht gesehen, ROADMAP M3 0c) und den Lösch-Hinweis aus `deleteAt` (lokal formatiert, M4 0c). Bereiche hängen Knöpfe über den Slot
 * `cardActions` an (`item/slots.ts`).
 */
export function PosterCard({ card }: { readonly card: ItemCard }) {
  const { t, i18n } = useTranslation();
  const { cardActions } = useItemSlots();
  const state = card.userState;
  const unwatched = state.unwatchedCount === null ? 0 : Number(state.unwatchedCount);
  const subtitle = cardSubtitle(card);
  const percent = state.watched || Number(state.positionTicks) <= 0 ? null : watchedPercent(state.positionTicks, card.runtimeSeconds);
  const preview = usePreview(card.id);
  const previewable = card.kind === 'movie' || card.kind === 'episode';
  return (
    <article className="poster-card" aria-label={card.title} {...(previewable ? preview.handlers : {})}>
      <Link to="/item/$id" params={{ id: card.id }} className="poster-link">
        <span className="poster-media">
          <Image image={card.poster} alt="" fallbackTitle={card.title} />
          {(card.kind === 'movie' || card.kind === 'episode') && <PreviewFrames urls={preview.urls} frame={preview.frame} />}
        </span>
        {/* Ohne Poster steht der Titel schon sichtbar auf der Fläche; hier bleibt er der Name des Links. */}
        <span className={card.poster === null ? 'poster-title sr-only' : 'poster-title'}>{card.title}</span>
        {subtitle !== null && <span className="poster-subtitle">{subtitle}</span>}
      </Link>
      {percent !== null && (
        <ProgressBar className="poster-progress" percent={percent} label={t('cards.progress', { percent })} />
      )}
      {card.deleteAt != null && (
        <p className="poster-delete-at">{t('cards.deleteAt', { date: formatDay(card.deleteAt, i18n.language) })}</p>
      )}
      {(state.watched || unwatched > 0 || state.favorite) && (
        <ul className="poster-marks" aria-label={t('cards.marks')}>
          {state.watched && <Mark kind="watched" symbol="✓" label={t('cards.watched')} />}
          {!state.watched && unwatched > 0 && <Mark kind="unwatched" symbol={String(unwatched)} label={t('cards.unwatched', { count: unwatched })} />}
          {state.favorite && <Mark kind="favorite" symbol="★" label={t('cards.favorite')} />}
        </ul>
      )}
      {cardActions.length > 0 && (
        <div className="poster-actions">
          {cardActions.map((entry) => (
            <entry.Component key={entry.order} card={card} />
          ))}
        </div>
      )}
    </article>
  );
}
