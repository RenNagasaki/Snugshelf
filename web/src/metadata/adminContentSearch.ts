/** Sort columns of `GET /admin/content` (server `AdminContentSort`). */
export const adminContentSorts = ['title', 'year', 'matchState', 'catalogueId', 'addedAt'] as const;
export type AdminContentSort = (typeof adminContentSorts)[number];

/** Search of `/admin/content` (D155): library, title search `q`, the unmatched filter, sort and page (from 1). */
export interface AdminContentSearch {
  readonly library?: string;
  readonly q?: string;
  readonly unmatched?: boolean;
  readonly sort?: AdminContentSort;
  readonly desc?: boolean;
  readonly page?: number;
}

const isTrue = (value: unknown) => value === true || value === 1 || value === '1' || value === 'true';

export function parseAdminContentSearch(search: Record<string, unknown>): AdminContentSearch {
  const { library, q, unmatched, sort, desc, page } = search;
  const pageNumber = typeof page === 'number' ? page : typeof page === 'string' ? Number(page) : NaN;
  return {
    ...(typeof library === 'string' && library !== '' ? { library } : {}),
    ...(typeof q === 'string' && q.trim() !== '' ? { q } : {}),
    ...(isTrue(unmatched) ? { unmatched: true } : {}),
    ...(typeof sort === 'string' && (adminContentSorts as readonly string[]).includes(sort) && sort !== 'title' ? { sort: sort as AdminContentSort } : {}),
    ...(isTrue(desc) ? { desc: true } : {}),
    ...(Number.isInteger(pageNumber) && pageNumber > 1 ? { page: pageNumber } : {}),
  };
}

/** Next search after a click on a column header: the same column flips the direction, another one starts ascending. */
export function sortBy(search: AdminContentSearch, column: AdminContentSort): AdminContentSearch {
  const current = search.sort ?? 'title';
  const desc = current === column ? !(search.desc ?? false) : false;
  return parseAdminContentSearch({ ...search, sort: column, desc, page: undefined });
}
