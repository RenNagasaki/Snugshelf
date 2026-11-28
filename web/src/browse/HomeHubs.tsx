import type { TFunction } from 'i18next';
import { useLayoutEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { HomeView } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import { handleRowKey, rovingLinks } from './keyboard';
import './browse.css';

type Hub = HomeView['hubs'][number];

/** Titel eines Hubs: `browse.hubs.<key>` mit dem Namen der Bibliothek, unbekannte Schlüssel roh. */
export function hubTitle(t: TFunction, hub: Hub, libraries: ReadonlyMap<string, string>): string {
  const library = hub.libraryId === null ? '' : (libraries.get(hub.libraryId) ?? '');
  return t(`browse.hubs.${hub.key}`, { library, defaultValue: hub.key });
}

/** Eine Reihe: ein Tab-Halt (zuletzt fokussierte Karte), Pfeile links/rechts, Pos1/Ende in der Reihe. */
export function HubRow({ hub, title, level = 2 }: { readonly hub: Hub; readonly title: string; readonly level?: 2 | 3 }) {
  const row = useRef<HTMLUListElement>(null);
  const [active, setActive] = useState(0);
  const index = Math.min(active, Math.max(0, hub.items.length - 1));
  useLayoutEffect(() => {
    rovingLinks(row.current, index);
  });
  const id = `hub-${hub.key}-${hub.libraryId ?? 'all'}`;
  return (
    <section className="hub" aria-labelledby={id}>
      {level === 2 ? <h2 id={id}>{title}</h2> : <h3 id={id}>{title}</h3>}
      <ul
        ref={row}
        className="hub-row"
        aria-labelledby={id}
        onKeyDown={(event) => {
          const next = handleRowKey(event);
          if (next !== null) setActive(next);
        }}
      >
        {hub.items.map((card) => (
          <li key={card.id} className="hub-cell">
            <PosterCard card={card} />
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
