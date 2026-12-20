import { useQuery } from '@tanstack/react-query';
import { useCallback, useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ContinueWatching, HomeCarousel } from '../browse/HomeBlocks';
import { continueCards, featuredCards, featuredMode, freshHubs, readHomeShape } from '../browse/home';
import { HomeSkeleton } from '../browse/HomeSkeleton';
import { HubRow, hubTitle } from '../browse/HomeHubs';
import { redrawHomeSeed } from '../browse/homeSeed';
import { libraryHomeQuery } from '../browse/queries';
import { SurpriseBlock } from '../surprise/SurpriseBlock';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { useLibraryTypes } from '../ui/libraries';
import { LibraryFrame } from './LibraryTabs';
import { libraryRows } from './libraryHome';
import '../browse/browse.css';

function LibraryHome({ libraryId, libraryName, libraryType }: { readonly libraryId: string; readonly libraryName: string; readonly libraryType: string }) {
  const { t } = useTranslation();
  const types = useLibraryTypes();
  const { api } = useServices();
  const appearance = useAppearance();
  const home = useQuery(libraryHomeQuery(api, libraryId));
  const hubs = useMemo(() => home.data?.hubs ?? [], [home.data]);
  const homeHero = appearance.data?.homeHero ?? readCachedAppearance().homeHero;
  const names = useMemo(() => new Map([[libraryId, libraryName]]), [libraryId, libraryName]);
  const { refetch } = home;
  const reshuffle = useCallback(() => {
    redrawHomeSeed();
    void refetch({ cancelRefetch: true });
  }, [refetch]);
  if (home.isError) return <ErrorText error={home.error} />;
  if (home.isPending) return <HomeSkeleton shape={readHomeShape(homeHero)} />;
  const fresh = freshHubs(hubs)[0];
  return (
    <>
      {homeHero && <HomeCarousel cards={featuredCards(hubs)} mode={featuredMode(hubs)} onReshuffle={reshuffle} />}
      <ContinueWatching cards={continueCards(hubs)} />
      {fresh !== undefined && <HubRow hub={fresh} title={t('home.fresh')} />}
      {libraryRows(hubs, types.data?.get(libraryType)?.series === true).map((hub) => (
        <HubRow key={hub.key} hub={hub} title={hubTitle(t, hub, names)} />
      ))}
      <SurpriseBlock libraryId={libraryId} />
    </>
  );
}

/**
 * Library tab Start `/library/$id` (D155): the home page blocks for one library (carousel, Griffbereit, Frisch
 * eingeraeumt, Naechste Folge for shows, Bald geloescht, Ungesehen, Ueberrasch mich); the watchlist is not part of it.
 */
export function LibraryStartTab({ id }: { readonly id: string }) {
  return (
    <LibraryFrame id={id}>
      {(library) => <LibraryHome libraryId={library.id} libraryName={library.name} libraryType={library.type} />}
    </LibraryFrame>
  );
}
