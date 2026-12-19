import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { unwrap } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { useServices } from '../../app/context';
import type { ScheduleSourceKind } from '../model';

export type ItemCard = components['schemas']['ItemCard'];

/** Search needs at least this many characters, like the search page. */
export const minSearchLength = 2;

/** Source search of the schedule editor: `GET /search`, cards of the entry's kind (seasons are picked through a show). */
export function useSourceSearch(q: string, kind: ScheduleSourceKind) {
  const { api } = useServices();
  const term = q.trim();
  const enabled = term.length >= minSearchLength && kind !== 'playlist';
  return useQuery({
    queryKey: ['livetv', 'sourceSearch', term],
    enabled,
    retry: false,
    placeholderData: keepPreviousData,
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/search', { params: { query: { q: term } }, signal })),
    select: (result): ItemCard[] => {
      if (kind === 'episode') return result.episodes;
      const wanted = kind === 'movie' ? 'movie' : 'show';
      return result.items.filter((card) => card.kind === wanted);
    },
  });
}

/** Seasons of a show (`GET /items/{id}/children`) for a season entry. */
export function useSeasons(showId: string | null) {
  const { api } = useServices();
  return useQuery({
    queryKey: ['livetv', 'seasons', showId],
    enabled: showId !== null,
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/children', { params: { path: { id: showId ?? '' } } })),
  });
}

/** Title of a card as the picker and the entry show it: episodes and seasons with their show. */
export function cardTitle(card: ItemCard): string {
  return card.showTitle !== null && card.kind !== 'show' && card.kind !== 'movie' ? `${card.showTitle}: ${card.title}` : card.title;
}
