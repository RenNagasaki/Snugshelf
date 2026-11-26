import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ContinueWatching, FreshShelf, HomeStage } from '../browse/HomeBlocks';
import { continueCards, freshCards, otherHubs, pickStageCard } from '../browse/home';
import { HomeHubs } from '../browse/HomeHubs';
import { LibraryGrid } from '../browse/LibraryGrid';
import type { GridSearch } from '../browse/gridState';
import { useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { itemKeys } from '../ui/items';
import { useLibraries } from '../ui/libraries';
import { useMe } from '../ui/me';
import '../browse/browse.css';

/**
 * Startseite (Vorlage „Startseite“, D116): Begrüßung, Bühne mit dem Neuesten (abschaltbar im Erscheinungsbild),
 * Weiterschauen, „Frisch eingeräumt“ über alle Bibliotheken, die übrigen Hubs als Reihen. Bibliotheken stehen in der
 * Hauptnavigation.
 */
export function BrowseHomePage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const me = useMe();
  const libraries = useLibraries();
  const appearance = useAppearance();
  const home = useQuery({ queryKey: itemKeys.home(), queryFn: async () => unwrap(await api.GET('/api/v1/home')) });
  const visible = (libraries.data ?? []).filter((l) => l.deletingAt === null);
  const names = new Map(visible.map((l) => [l.id, l.name]));
  const hubs = home.data?.hubs ?? [];
  const stage = appearance.data?.homeHero === false ? null : pickStageCard(hubs);
  return (
    <div className="home">
      <h2 className="home-welcome">{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      {libraries.isSuccess && visible.length === 0 && <p>{t('home.empty')}</p>}
      {home.isError && <ErrorText error={home.error} />}
      {stage !== null && <HomeStage key={stage.id} card={stage} />}
      <ContinueWatching cards={continueCards(hubs)} />
      <FreshShelf cards={freshCards(hubs)} />
      <HomeHubs hubs={otherHubs(hubs)} libraries={names} />
    </div>
  );
}

/** Raster einer Bibliothek (`/library/$id`). */
export function LibraryPage({ id, search }: { readonly id: string; readonly search: GridSearch }) {
  return <LibraryGrid libraryId={id} search={search} />;
}
