import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ContinueWatching, FreshShelf, HomeCarousel } from '../browse/HomeBlocks';
import { continueCards, featuredCards, freshHubs, homeShape, otherHubs, readHomeShape, rememberHomeShape } from '../browse/home';
import { HomeSkeleton } from '../browse/HomeSkeleton';
import { HomeHubs } from '../browse/HomeHubs';
import { homeQuery } from '../browse/queries';
import { LibraryGrid } from '../browse/LibraryGrid';
import type { GridSearch } from '../browse/gridState';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { useLibraries } from '../ui/libraries';
import { useMe } from '../ui/me';
import '../browse/browse.css';

/**
 * Startseite (Vorlage „Startseite“, D116): Begrüßung, Karussell „Neu auf deinem Regal“ (abschaltbar im Erscheinungsbild, D121),
 * Weiterschauen, „Frisch eingeräumt“ je Bibliothek, die übrigen Hubs als Reihen. Bibliotheken stehen in der
 * Hauptnavigation.
 */
export function BrowseHomePage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const me = useMe();
  const libraries = useLibraries();
  const appearance = useAppearance();
  const home = useQuery(homeQuery(api));
  const visible = (libraries.data ?? []).filter((l) => l.deletingAt === null);
  const names = new Map(visible.map((l) => [l.id, l.name]));
  const hubs = home.data?.hubs ?? [];
  const homeHero = appearance.data?.homeHero ?? readCachedAppearance().homeHero;
  const featured = homeHero ? featuredCards(hubs) : [];
  const loaded = home.data;
  useEffect(() => {
    if (loaded !== undefined) rememberHomeShape(homeShape(loaded.hubs, homeHero));
  }, [loaded, homeHero]);
  return (
    <div className="home">
      <h2 className="home-welcome">{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      {libraries.isSuccess && visible.length === 0 && <p>{t('home.empty')}</p>}
      {home.isError && <ErrorText error={home.error} />}
      {home.isPending && <HomeSkeleton shape={readHomeShape(homeHero)} />}
      <HomeCarousel cards={featured} />
      <ContinueWatching cards={continueCards(hubs)} />
      <FreshShelf hubs={freshHubs(hubs)} libraries={names} />
      <HomeHubs hubs={otherHubs(hubs)} libraries={names} />
    </div>
  );
}

/** Raster einer Bibliothek (`/library/$id`). */
export function LibraryPage({ id, search }: { readonly id: string; readonly search: GridSearch }) {
  return <LibraryGrid libraryId={id} search={search} />;
}
