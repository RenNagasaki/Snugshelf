import { queryOptions, useQuery } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { unwrap, type ApiClient } from '../../api/client';
import { ApiError, problemExtension } from '../../api/problem';
import type { components } from '../../api/schema.gen';
import { useServices } from '../../app/context';
import { watchedPercent } from '../../ui/format';
import { itemKeys, type ItemDetail } from '../../ui/items';

export type PlayTarget = components['schemas']['PlayTargetView'];

export const playTargetKey = (id: string) => [...itemKeys.all, 'play-target', id] as const;

/**
 * `GET /items/{id}/play-target` (D122, Feedback J T3): what Play on the item starts, its resume state and, for a show,
 * the season its detail page opens. Fresh on every mount: returning from the player must show the new state.
 */
export function playTargetQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: playTargetKey(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/play-target', { params: { path: { id } } })),
    staleTime: 0,
    retry: (failures, error) => failures < 1 && !(error instanceof ApiError && error.problem.status < 500),
  });
}

/** The play target of the item, one query shared by the play button, the poster and the season choice. */
export function usePlayTarget(id: string) {
  const { api } = useServices();
  return useQuery(playTargetQuery(api, id));
}

/** The season a show opens: from the target, else from the 409 `item.nothing_to_play` body; `null` without one. */
export function openSeasonOf(query: { readonly data?: PlayTarget | undefined; readonly error: unknown }): string | null {
  if (query.data !== undefined) return query.data.openSeasonId;
  const fromProblem = problemExtension(query.error, 'openSeasonId');
  return typeof fromProblem === 'string' ? fromProblem : null;
}

/** Progress of the target in whole percent (position over runtime, 0 to 100); `null` when it does not resume. */
export function targetPercent(target: PlayTarget): number | null {
  return target.resume ? watchedPercent(target.positionTicks, target.runtimeSeconds) : null;
}

/**
 * Season and episode of the target below the poster of a show ("Season 2 – Episode 3") or a season ("Episode 3"), the
 * wording of the server views; `null` for other kinds or when a number is missing.
 */
export function targetCaption(t: TFunction, kind: ItemDetail['kind'], target: PlayTarget): string | null {
  const episode = target.episodeNumber === null ? null : String(target.episodeNumber);
  if (episode === null) return null;
  if (kind === 'season') return t('item.playTarget.episode', { episode });
  if (kind !== 'show' || target.seasonNumber === null) return null;
  return t('item.playTarget.seasonEpisode', { season: String(target.seasonNumber), episode });
}
