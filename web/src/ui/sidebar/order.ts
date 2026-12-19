import type { ReactElement } from 'react';

/** Keys the server accepts for one sidebar order (`PUT /users/me/sidebar-order`, D150). */
export const maxSidebarKeys = 200;

/**
 * One link of the sortable sidebar list (D150). `key` is stable across languages and devices (`home`, `library:<id>`);
 * `link` is the rendered `<Link>`, `label` names it in the reorder mode.
 */
export interface SidebarLink {
  readonly key: string;
  readonly label: string;
  readonly link: ReactElement;
  /** Reserved place while the data loads (CLS); never a row of the reorder mode. */
  readonly placeholder?: boolean;
}

/** Saved keys with a link in saved order, then the remaining links in default order. */
export function applyOrder<T extends { readonly key: string }>(links: readonly T[], saved: readonly string[]): T[] {
  const byKey = new Map(links.map((link) => [link.key, link]));
  const ordered: T[] = [];
  for (const key of saved) {
    const link = byKey.get(key);
    if (link === undefined) continue;
    ordered.push(link);
    byKey.delete(key);
  }
  return [...ordered, ...links.filter((link) => byKey.has(link.key))];
}

/**
 * The order to store after this client reordered `visible`: saved keys without a link here (another client's keys, a
 * library not visible right now) keep their place relative to their neighbours. At most `maxSidebarKeys`; keys past it
 * fall back to the default order.
 */
export function mergeForSave(visible: readonly string[], saved: readonly string[]): string[] {
  const shown = new Set(visible);
  const merged: string[] = [];
  let next = 0;
  for (const key of saved) {
    if (shown.has(key)) {
      const own = visible[next];
      if (own !== undefined) merged.push(own);
      next++;
    } else {
      merged.push(key);
    }
  }
  return [...merged, ...visible.slice(next)].slice(0, maxSidebarKeys);
}

/** Reset for this client: only the saved keys it has no link for stay, so it shows its default order. */
export function resetOrder(visible: readonly string[], saved: readonly string[]): string[] {
  const shown = new Set(visible);
  return saved.filter((key) => !shown.has(key));
}

/** `key` moved by `delta` places, clamped to the list. */
export function moveBy(keys: readonly string[], key: string, delta: number): string[] {
  const from = keys.indexOf(key);
  if (from < 0) return [...keys];
  return moveIndex(keys, from, Math.min(keys.length - 1, Math.max(0, from + delta)));
}

export function moveTo(keys: readonly string[], key: string, end: 'first' | 'last'): string[] {
  const from = keys.indexOf(key);
  if (from < 0) return [...keys];
  return moveIndex(keys, from, end === 'first' ? 0 : keys.length - 1);
}

export function moveIndex(keys: readonly string[], from: number, to: number): string[] {
  const next = [...keys];
  const [moved] = next.splice(from, 1);
  if (moved !== undefined) next.splice(to, 0, moved);
  return next;
}

/** Index a dragged row lands on: the number of other rows whose vertical midpoint lies above `y`. */
export function targetIndex(rows: readonly { readonly top: number; readonly height: number }[], dragged: number, y: number): number {
  let index = 0;
  rows.forEach((row, i) => {
    if (i !== dragged && row.top + row.height / 2 < y) index++;
  });
  return index;
}
