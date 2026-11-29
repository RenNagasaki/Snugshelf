import { useInfiniteQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useCallback, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useAuth, useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { itemKeys, type ItemCard } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import { VirtualGrid } from '../ui/VirtualGrid';
import './item-state.css';
import { PosterGridBones, Skeleton } from '../ui/Skeleton';

export type StateList = 'watchlist' | 'favorites';

const pageSize = 100;

/** Abfrage je Liste (D127): Merkliste zuletzt gemerkt zuerst, Favoriten nach Titel, über alle Bibliotheken. */
export const stateListQuery = {
  watchlist: { watchlist: true, sort: 'watchlistAddedAt', desc: true },
  favorites: { favorite: true },
} as const;

/** Was gerade abgewählt wurde, verschwindet sofort, ohne auf das Neuladen zu warten. */
export function stillListed(list: StateList, card: ItemCard): boolean {
  return list === 'watchlist' ? card.userState.watchlist : card.userState.favorite;
}

/** Seite „Merkliste“ bzw. „Favoriten“: eigene Items über alle sichtbaren Bibliotheken als Raster. */
export function StateListPage({ list, children }: { readonly list: StateList; readonly children?: ReactNode }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const query = stateListQuery[list];
  const items = useInfiniteQuery({
    queryKey: itemKeys.list(null, query),
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam }) =>
      unwrap(await api.GET('/api/v1/items', { params: { query: { limit: pageSize, ...query, ...(pageParam === null ? {} : { cursor: pageParam }) } } })),
    getNextPageParam: (last) => last.nextCursor ?? null,
  });
  const { hasNextPage, isFetchingNextPage, fetchNextPage } = items;
  const loadMore = useCallback(() => {
    if (hasNextPage && !isFetchingNextPage) void fetchNextPage();
  }, [hasNextPage, isFetchingNextPage, fetchNextPage]);
  const cards = (items.data?.pages.flatMap((p) => p.items) ?? []).filter((card) => stillListed(list, card));
  return (
    <section className="state-list">
      <h2>{t(`itemState.lists.${list}.title`)}</h2>
      <ErrorText error={items.error} />
      {items.isPending && (
        <Skeleton>
          <PosterGridBones />
        </Skeleton>
      )}
      {items.isSuccess && cards.length === 0 && <p>{t(`itemState.lists.${list}.empty`)}</p>}
      {cards.length > 0 && (
        <VirtualGrid
          items={cards}
          getKey={(card) => card.id}
          renderItem={(card) => <PosterCard card={card} />}
          label={t(`itemState.lists.${list}.title`)}
          onEndReached={loadMore}
        />
      )}
      {children}
    </section>
  );
}

function BookmarkIcon() {
  return (
    <svg aria-hidden="true" width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round">
      <path d="M6 3h12v18l-6-4.5L6 21z" />
    </svg>
  );
}

function HeartIcon() {
  return (
    <svg aria-hidden="true" width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinejoin="round">
      <path d="M12 20s-7.5-4.6-7.5-10.1A4.4 4.4 0 0 1 12 7.1a4.4 4.4 0 0 1 7.5 2.8C19.5 15.4 12 20 12 20z" />
    </svg>
  );
}

/** Knöpfe nur mit Symbol in der Kopfzeile (Slot `header`, nach der Suche, vor „Admin“ und Profil). */
export function StateListLinks() {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  const watchlist = t('itemState.lists.watchlist.title');
  const favorites = t('itemState.lists.favorites.title');
  return (
    <>
      <Link to="/watchlist" className="button icon-link" aria-label={watchlist} title={watchlist}>
        <BookmarkIcon />
      </Link>
      <Link to="/favorites" className="button icon-link" aria-label={favorites} title={favorites}>
        <HeartIcon />
      </Link>
    </>
  );
}
