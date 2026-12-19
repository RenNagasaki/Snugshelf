type FacetCount = { readonly value: string; readonly count: number | string };

export type Decade = { readonly from: number; readonly to: number; readonly count: number };

/** Genre tiles: every genre with titles, most titles first, then by name. */
export function genreTiles(genres: readonly FacetCount[], locale: string): { name: string; count: number }[] {
  return genres
    .map((g) => ({ name: g.value, count: Number(g.count) }))
    .filter((g) => g.count > 0)
    .sort((a, b) => b.count - a.count || a.name.localeCompare(b.name, locale));
}

/** Decade timeline from the year facet: years summed per decade, oldest first; years that are no number drop. */
export function decades(years: readonly FacetCount[]): Decade[] {
  const sums = new Map<number, number>();
  for (const y of years) {
    const year = Number(y.value);
    const count = Number(y.count);
    if (!Number.isInteger(year) || !(count > 0)) continue;
    const from = Math.floor(year / 10) * 10;
    sums.set(from, (sums.get(from) ?? 0) + count);
  }
  return [...sums.entries()].sort((a, b) => a[0] - b[0]).map(([from, count]) => ({ from, to: from + 9, count }));
}
