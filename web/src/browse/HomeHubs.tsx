import type { TFunction } from 'i18next';
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Icon, iconPaths } from '../ui/icons';
import type { HomeView, ItemCard } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import { handleRowKey, rovingLinks } from './keyboard';
import { useRowScroll } from './rowScroll';
import './browse.css';

type Hub = HomeView['hubs'][number];

/** Titel eines Hubs: `browse.hubs.<key>` mit dem Namen der Bibliothek, unbekannte Schlüssel roh. */
export function hubTitle(t: TFunction, hub: Hub, libraries: ReadonlyMap<string, string>): string {
  const library = hub.libraryId === null ? '' : (libraries.get(hub.libraryId) ?? '');
  return t(`browse.hubs.${hub.key}`, { library, defaultValue: hub.key });
}

type HubRowProps = {
  readonly hub: Hub;
  readonly title: string;
  readonly level?: 2 | 3;
  /** Karte je Eintrag, sonst `PosterCard`; der Link der Karte trägt `poster-link` (Pfeiltasten). */
  readonly renderCard?: (card: ItemCard) => ReactNode;
  /** Breite Zellen für Karten im Verhältnis 16:9. */
  readonly wide?: boolean;
};

/**
 * Eine Reihe: ein Tab-Halt (zuletzt fokussierte Karte), Pfeile links/rechts, Pos1/Ende in der Reihe. Läuft sie über,
 * blättern `<` und `>` neben dem Titel um knapp eine Breite.
 */
export function HubRow({ hub, title, level = 2, renderCard, wide = false }: HubRowProps) {
  const { t } = useTranslation();
  const row = useRef<HTMLUListElement>(null);
  const [active, setActive] = useState(0);
  const index = Math.min(active, Math.max(0, hub.items.length - 1));
  const scroll = useRowScroll(row, hub.items.length);
  useLayoutEffect(() => {
    rovingLinks(row.current, index);
  });
  const id = `hub-${hub.key}-${hub.libraryId ?? 'all'}`;
  return (
    <section className="hub" aria-labelledby={id}>
      <div className="hub-head">
        {level === 2 ? <h2 id={id}>{title}</h2> : <h3 id={id}>{title}</h3>}
        {(scroll.back || scroll.forward) && (
          <div className="hub-scroll">
            <button
              type="button"
              className="hub-scroll-button"
              aria-label={t('home.rowBack', { title })}
              aria-controls={`${id}-row`}
              disabled={!scroll.back}
              onClick={() => {
                scroll.scroll(-1);
              }}
            >
              <Icon d={iconPaths.previous} size={20} />
            </button>
            <button
              type="button"
              className="hub-scroll-button"
              aria-label={t('home.rowForward', { title })}
              aria-controls={`${id}-row`}
              disabled={!scroll.forward}
              onClick={() => {
                scroll.scroll(1);
              }}
            >
              <Icon d={iconPaths.next} size={20} />
            </button>
          </div>
        )}
      </div>
      <ul
        ref={row}
        id={`${id}-row`}
        className={wide ? 'hub-row hub-row-wide' : 'hub-row'}
        aria-labelledby={id}
        onKeyDown={(event) => {
          const next = handleRowKey(event);
          if (next !== null) setActive(next);
        }}
      >
        {hub.items.map((card) => (
          <li key={card.id} className="hub-cell">
            {renderCard === undefined ? <PosterCard card={card} /> : renderCard(card)}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Hubs der Startseite als horizontale Reihen (`GET /home`). */
export function HomeHubs({ hubs, libraries }: { readonly hubs: readonly Hub[]; readonly libraries: ReadonlyMap<string, string> }) {
  const { t } = useTranslation();
  return (
    <>
      {hubs.map((hub) => (
        <HubRow key={`${hub.key}-${hub.libraryId ?? 'all'}`} hub={hub} title={hubTitle(t, hub, libraries)} />
      ))}
    </>
  );
}
