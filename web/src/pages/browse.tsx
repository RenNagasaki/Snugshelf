import { useQuery } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, type ReactNode } from 'react';
import { Navigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { shelfLibraries } from '../browse/carouselChoice';
import { ContinueWatching, FreshShelf, HomeCarousel } from '../browse/HomeBlocks';
import { RecommendationsBlock } from '../social/RecommendationsBlock';
import { SurpriseBlock } from '../surprise/SurpriseBlock';
import { continueCards, featuredCards, featuredKey, featuredMode, freshHubs, homeShape, namedHubs, readHomeShape, rememberHomeShape } from '../browse/home';
import { HomeSkeleton } from '../browse/HomeSkeleton';
import { HomeHubs } from '../browse/HomeHubs';
import { redrawHomeSeed } from '../browse/homeSeed';
import { homeQuery } from '../browse/queries';
import { LibraryStartTab } from '../library/LibraryStartTab';
import type { GridSearch } from '../browse/gridState';
import { defaultShelves, homeOrder, hubsOf, isShelfOn, shelfHubs, unshelvedHubs, useHomeShelves, type ShelfKey } from '../browse/shelves';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { useDrawableItems } from '../ui/items';
import { useLibraries, useLibraryTypes } from '../ui/libraries';
import { useMe } from '../ui/me';
import { forgetHomeBackdrop } from '../ui/PageBackdrop';
import '../browse/browse.css';

/**
 * Startseite (Vorlage „Startseite“, D116, D129): Begrüßung, dann die Fächer, jedes eine eigene Komponente: Karussell
 * „Neu auf deinem Regal“ (abschaltbar im Erscheinungsbild für alle, D121), Griffbereit, „Frisch eingeräumt“ je Bibliothek,
 * die übrigen Hubs als Reihen. Welche Fächer in welcher Reihenfolge stehen, wählt jede Person unter `/sections`
 * (`browse/shelves.ts`, gespeichert auf dem Server).
 */
export function BrowseHomePage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const me = useMe();
  const libraries = useLibraries();
  const appearance = useAppearance();
  const home = useQuery(homeQuery(api));
  const homeData = useDrawableItems(home.data);
  const types = useLibraryTypes();
  const visible = useMemo(() => shelfLibraries(libraries.data ?? [], types.data), [libraries.data, types.data]);
  const names = useMemo(() => new Map(visible.map((l) => [l.id, l.name])), [visible]);
  const own = useHomeShelves(me.data?.id);
  const shelves = own.shelves ?? (me.isError ? defaultShelves.shelves : undefined);
  const loaded = homeData !== undefined && libraries.data !== undefined && !types.isPending && shelves !== undefined;
  const hubs = useMemo(
    () => (loaded ? namedHubs(shelfHubs(homeData.hubs, shelves), names) : []),
    [loaded, homeData, shelves, names],
  );
  const homeHero = (appearance.data?.homeHero ?? readCachedAppearance().homeHero) && (shelves === undefined || isShelfOn(shelves, featuredKey));
  const featured = homeHero ? featuredCards(hubs) : [];
  useEffect(() => {
    if (loaded) rememberHomeShape(homeShape(hubs, homeHero));
  }, [loaded, hubs, homeHero]);
  const { refetch } = home;
  const reshuffle = useCallback(() => {
    redrawHomeSeed();
    void refetch({ cancelRefetch: true });
  }, [refetch]);
  const noCarousel = loaded && featured.length === 0;
  useEffect(() => {
    if (noCarousel) forgetHomeBackdrop();
  }, [noCarousel]);
  const block = (key: ShelfKey): ReactNode => {
    switch (key) {
      case 'featured':
        return <HomeCarousel key={key} cards={featured} mode={featuredMode(hubs)} onReshuffle={reshuffle} />;
      case 'continue-watching':
        return <ContinueWatching key={key} cards={continueCards(hubs)} />;
      case 'recommendations':
        return <RecommendationsBlock key={key} />;
      case 'recently-added':
        return <FreshShelf key={key} hubs={freshHubs(hubs)} libraries={names} />;
      case 'surprise':
        return <SurpriseBlock key={key} />;
      default:
        return <HomeHubs key={key} hubs={hubsOf(hubs, key)} libraries={names} />;
    }
  };
  return (
    <div className="home">
      <h2 className="home-welcome">{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      {libraries.isSuccess && types.isSuccess && visible.length === 0 && <p>{t('home.empty')}</p>}
      {home.isError && <ErrorText error={home.error} />}
      {libraries.isError && <ErrorText error={libraries.error} />}
      {(home.isPending || libraries.isPending || types.isPending || shelves === undefined) && <HomeSkeleton shape={readHomeShape(homeHero)} />}
      {shelves !== undefined && homeOrder(shelves).map(block)}
      <HomeHubs hubs={unshelvedHubs(hubs)} libraries={names} />
    </div>
  );
}

/**
 * `/library/$id` is the library tab Start (D155). The grid moved to the Regal tab: an old link with grid filters in the
 * search lands there with the same filters.
 */
export function LibraryPage({ id, search }: { readonly id: string; readonly search: GridSearch }) {
  if (Object.keys(search).length > 0) return <Navigate to="/library/$id/shelf" params={{ id }} search={search} replace />;
  return <LibraryStartTab id={id} />;
}
