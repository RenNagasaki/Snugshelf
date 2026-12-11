import { Link } from '@tanstack/react-router';
import { useEffect, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ProgressBar } from '../ui/blocks';
import { IconButton, IconLink } from '../ui/IconButton';
import { watchedPercent } from '../ui/format';
import { Image } from '../ui/Image';
import { useItemDetail } from '../ui/itemDetail';
import type { HomeView, ItemCard, ItemDetail, ItemImage } from '../ui/items';
import { PageBackdrop } from '../ui/PageBackdrop';
import { ItemThemeMusic } from '../ui/ThemeMusic';
import { isPlayable } from '../player/PlayButton';
import { formatRuntime, imageOf } from '../item/detail/format';
import { cardSubtitle } from '../ui/PosterCard';
import { carouselStep, remainingMinutes, type CarouselMode } from './home';
import { HubRow } from './HomeHubs';
import './browse.css';

type Hub = HomeView['hubs'][number];

function imageOfKinds(detail: ItemDetail | undefined, first: ItemImage['kind'], second: ItemImage['kind']) {
  return imageOf(detail?.images, first) ?? imageOf(detail?.images, second);
}

/** Eine Folie der Bühne: Szenenbild, Titel, Inhalt und Eckdaten. Setzt auch den Seitenhintergrund (`home`, D151). */
function StageSlide({ card, label, eyebrow }: { readonly card: ItemCard; readonly label: string; readonly eyebrow: string }) {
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
    <div className="stage-slide" role="group" aria-roledescription={t('home.slide')} aria-label={label}>
      <PageBackdrop image={backdrop} kind="home" />
      <ItemThemeMusic url={detail?.themeUrl} />
      {backdrop !== null && <Image image={backdrop} alt="" ratio="backdrop" sizes="100vw" className="stage-image" />}
      <div className="stage-body">
        <p className="stage-eyebrow">{eyebrow}</p>
        <h2 id="stage-title" className="stage-title">
          {card.title}
        </h2>
        {detail?.summary != null && detail.summary !== '' && <p className="stage-summary">{detail.summary}</p>}
        {meta.length > 0 && <p className="stage-meta">{meta.join(' · ')}</p>}
      </div>
    </div>
  );
}

/** Abstand, in dem das Karussell von selbst weiterspringt (D121). */
export const carouselIntervalMs = 30_000;

/**
 * Karussell (D121, WAI-ARIA Carousel): die neuesten oder, nach der Wahl der Person auf `/sections`, zufällige Filme und
 * Serien (D152; Eyebrow und Regionsname folgen `mode`), alle 30 s weiter, von Hand per Pfeilen und Punkten. Steht still,
 * solange Maus oder Fokus darauf liegen oder „Anhalten“ gedrückt ist (WCAG 2.2.2). Der Seitenhintergrund folgt der Folie.
 */
export function HomeCarousel({
  cards,
  mode = 'newest',
  onReshuffle,
}: {
  readonly cards: readonly ItemCard[];
  readonly mode?: CarouselMode;
  /** Random mode: draw a new selection for this document (D152), the carousel shows slide 1 again. */
  readonly onReshuffle?: () => void;
}) {
  const { t } = useTranslation();
  const eyebrow = mode === 'random' ? t('home.stageEyebrowRandom') : t('home.stageEyebrow');
  const [index, setIndex] = useState(0);
  const [paused, setPaused] = useState(false);
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const count = cards.length;
  const current = Math.min(index, Math.max(0, count - 1));
  const rotating = count > 1 && !paused && !hovered && !focused;
  useEffect(() => {
    if (!rotating) return;
    const timer = setTimeout(() => {
      setIndex((i) => carouselStep(i, 1, count));
    }, carouselIntervalMs);
    return () => {
      clearTimeout(timer);
    };
  }, [rotating, current, count]);
  const card = cards[current];
  if (card === undefined) return null;
  const label = t('home.slideOf', { n: current + 1, count });
  const reshuffles = mode === 'random' && onReshuffle !== undefined;
  return (
    <section
      className="stage"
      aria-roledescription={t('home.carousel')}
      aria-label={eyebrow}
      onMouseEnter={() => {
        setHovered(true);
      }}
      onMouseLeave={() => {
        setHovered(false);
      }}
      onFocus={() => {
        setFocused(true);
      }}
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) setFocused(false);
      }}
    >
      <div className="stage-live" aria-live={rotating ? 'off' : 'polite'}>
        <StageSlide key={card.id} card={card} label={label} eyebrow={eyebrow} />
      </div>
      <div className="stage-controls">
        <IconLink
          to="/item/$id"
          params={{ id: card.id }}
          icon="details"
          className="stage-control"
          label={t('home.detailsOf', { title: card.title })}
          tipAlign={count > 1 || reshuffles ? undefined : 'end'}
        />
        {reshuffles && (
          <IconButton
            icon="shuffle"
            className="stage-control"
            label={t('home.reshuffle')}
            tipAlign={count > 1 ? undefined : 'end'}
            onClick={() => {
              setIndex(0);
              onReshuffle();
            }}
          />
        )}
        {count > 1 && (
          <>
            <IconButton
              icon={paused ? 'play' : 'pause'}
              className="stage-control stage-pause"
              size={18}
              label={paused ? t('home.carouselResume') : t('home.carouselPause')}
              onClick={() => {
                setPaused((p) => !p);
              }}
            />
            <IconButton
              icon="previous"
              className="stage-control"
              label={t('home.carouselPrevious')}
              onClick={() => {
                setIndex(carouselStep(current, -1, count));
              }}
            />
            <div className="stage-dots" role="group" aria-label={t('home.carouselPick')}>
              {cards.map((c, i) => (
                <button
                  key={c.id}
                  type="button"
                  className="stage-dot"
                  aria-label={t('home.slideOf', { n: i + 1, count })}
                  aria-current={i === current ? 'true' : undefined}
                  onClick={() => {
                    setIndex(i);
                  }}
                />
              ))}
            </div>
            <IconButton
              icon="next"
              className="stage-control"
              label={t('home.carouselNext')}
              tipAlign="end"
              onClick={() => {
                setIndex(carouselStep(current, 1, count));
              }}
            />
          </>
        )}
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
  return percent === null ? null : <ProgressBar className="continue-progress" percent={percent} label={t('cards.progress', { percent })} />;
}

function ContinueLink({ card, className, children }: { readonly card: ItemCard; readonly className: string; readonly children: ReactNode }) {
  return isPlayable(card.kind) ? (
    <Link to="/play/$id" params={{ id: card.id }} className={className}>
      {children}
    </Link>
  ) : (
    <Link to="/item/$id" params={{ id: card.id }} className={className}>
      {children}
    </Link>
  );
}

function continueTitle(card: ItemCard): string {
  return card.kind === 'episode' && card.showTitle !== null ? card.showTitle : card.title;
}

function ContinueFeature({ card }: { readonly card: ItemCard }) {
  const still = useContinueStill(card);
  const title = continueTitle(card);
  return (
    <li className="continue-feature">
      <ContinueLink card={card} className="continue-feature-link">
        {still !== null && <Image image={still} alt="" ratio="backdrop" sizes="(min-width: 60rem) 50vw, 100vw" className="continue-still" />}
        <span className="continue-feature-body">
          <span className="continue-feature-title">{title}</span>
          <Remaining card={card} />
          <Progress card={card} />
        </span>
      </ContinueLink>
    </li>
  );
}

/** Standbild im Verhältnis 16:9: Szenenbild, sonst Hintergrund. */
function useContinueStill(card: ItemCard) {
  return imageOfKinds(useItemDetail(card.id).data, 'thumb', 'backdrop');
}

function ContinueRow({ card }: { readonly card: ItemCard }) {
  const still = useContinueStill(card);
  return (
    <li className="continue-row">
      <ContinueLink card={card} className="continue-row-link">
        <Image image={still} alt="" ratio="backdrop" sizes="8rem" className="continue-thumb" />
        <span className="continue-row-body">
          <span className="continue-row-title">{continueTitle(card)}</span>
          <Remaining card={card} />
          <Progress card={card} />
        </span>
      </ContinueLink>
    </li>
  );
}

/** Karte der Reihe „Mehr zum Weiterschauen“: 16:9 wie die Felder darüber; `poster-link` für die Pfeiltasten der Reihe. */
function ContinueTile({ card }: { readonly card: ItemCard }) {
  const still = useContinueStill(card);
  const title = continueTitle(card);
  return (
    <ContinueLink card={card} className="poster-link continue-tile">
      <Image image={still} alt="" ratio="backdrop" sizes="16rem" fallbackTitle={title} />
      {/* Ohne Bild steht der Titel schon auf der Fläche; hier bleibt er der Name des Links. */}
      <span className={still === null ? 'poster-title sr-only' : 'poster-title'}>{title}</span>
      <Remaining card={card} />
      <Progress card={card} />
    </ContinueLink>
  );
}

/** Griffbereit (Weiterschauen): alles im Verhältnis 16:9, das jüngste groß, drei daneben, weitere als Reihe darunter. */
export function ContinueWatching({ cards }: { readonly cards: readonly ItemCard[] }) {
  const { t } = useTranslation();
  const [first, ...rest] = cards;
  if (first === undefined) return null;
  const side = rest.slice(0, 3);
  const more = rest.slice(3);
  return (
    <section className="continue" aria-labelledby="continue-title">
      <h2 id="continue-title">
        {t('browse.hubs.continue-watching')}
      </h2>
      <ul className="continue-grid">
        <ContinueFeature card={first} />
        {side.map((card) => (
          <ContinueRow key={card.id} card={card} />
        ))}
      </ul>
      {more.length > 0 && (
        <HubRow
          hub={{ key: 'continue-more', libraryId: null, items: more }}
          title={t('home.continueMore')}
          wide
          renderCard={(card) => <ContinueTile card={card} />}
        />
      )}
    </section>
  );
}

/** „Frisch eingeräumt“ (D121): je Bibliothek eine Reihe mit ihrem Namen, in der Reihenfolge des Servers. */
export function FreshShelf({ hubs, libraries }: { readonly hubs: readonly Hub[]; readonly libraries: ReadonlyMap<string, string> }) {
  const { t } = useTranslation();
  if (hubs.length === 0) return null;
  return (
    <section className="fresh" aria-labelledby="fresh-title">
      <h2 id="fresh-title">{t('home.fresh')}</h2>
      {hubs.map((hub) => (
        <HubRow
          key={hub.libraryId ?? 'all'}
          hub={hub}
          level={3}
          title={hub.libraryId === null ? t('home.fresh') : (libraries.get(hub.libraryId) ?? '')}
        />
      ))}
    </section>
  );
}
