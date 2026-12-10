import { useInfiniteQuery, type QueryKey } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { IconButton } from '../ui/IconButton';

/** Seiten der Cursor-Listen (`…Page`: Kandidaten, Markierungen, Papierkorb, D107 (4)). */
export interface CursorPage<T> {
  readonly items: readonly T[];
  readonly nextCursor: string | null;
}

export const pageSize = 100;

/** Liste mit Cursor: Seiten über `useInfiniteQuery`, `items` = alle geladenen Zeilen. Events verwerfen über das Präfix des Schlüssels. */
export function useCursorList<T>(queryKey: QueryKey, fetchPage: (cursor: string | null, signal: AbortSignal) => Promise<CursorPage<T>>) {
  const query = useInfiniteQuery({
    queryKey,
    initialPageParam: null as string | null,
    queryFn: async ({ pageParam, signal }) => fetchPage(pageParam, signal),
    getNextPageParam: (page) => page.nextCursor,
  });
  return { query, items: (query.data?.pages ?? []).flatMap((p) => p.items) };
}

export function MoreButton({ query }: { readonly query: ReturnType<typeof useCursorList>['query'] }) {
  const { t } = useTranslation();
  if (!query.hasNextPage) return null;
  return (
    <IconButton icon="chevronDown" tipAlign="start" label={t('admin.cleanup.more')} disabled={query.isFetchingNextPage} onClick={() => { void query.fetchNextPage(); }} />
  );
}
