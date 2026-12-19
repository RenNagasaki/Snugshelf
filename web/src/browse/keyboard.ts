import type { KeyboardEvent } from 'react';

/**
 * Tastatur in Rastern und Reihen (Plan `m2-browse`): Pfeile bewegen den Fokus zwischen den Karten-Links
 * (`a.poster-link` aus `ui/PosterCard`). Im Raster zählt die Position aus `aria-posinset` (das virtualisierte Raster
 * rendert nur sichtbare Zeilen), in einer Hub-Reihe der Index, mit nur einem Tab-Halt je Reihe (roving tabindex).
 */

/** Ziel-Position (1-basiert) im Raster für eine Taste, `null` = Taste gehört nicht dazu oder Rand erreicht. */
export function gridTarget(key: string, position: number, columns: number, total: number): number | null {
  const next =
    key === 'ArrowRight' ? position + 1
    : key === 'ArrowLeft' ? position - 1
    : key === 'ArrowDown' ? position + columns
    : key === 'ArrowUp' ? position - columns
    : key === 'Home' ? 1
    : key === 'End' ? total
    : null;
  return next === null || next < 1 || next > total || next === position ? null : next;
}

/** Ziel-Index (0-basiert) in einer Reihe, `null` = Taste gehört nicht dazu oder Rand erreicht. */
export function rowTarget(key: string, index: number, count: number): number | null {
  const next =
    key === 'ArrowRight' ? index + 1
    : key === 'ArrowLeft' ? index - 1
    : key === 'Home' ? 0
    : key === 'End' ? count - 1
    : null;
  return next === null || next < 0 || next >= count || next === index ? null : next;
}

const cardLink = 'a.poster-link';

function focus(link: HTMLElement | null | undefined): boolean {
  if (link == null) return false;
  link.focus();
  try {
    link.scrollIntoView({ block: 'nearest', inline: 'nearest' });
  } catch {
    // ohne Layout (jsdom): Fokus reicht
  }
  return true;
}

/** `onKeyDown` um ein `VirtualGrid` mit Karten. */
export function handleGridKey(event: KeyboardEvent<HTMLElement>): void {
  const target = event.target as HTMLElement;
  if (!target.matches(cardLink)) return;
  const cell = target.closest<HTMLElement>('[aria-posinset]');
  const grid = target.closest<HTMLElement>('.vgrid');
  if (cell === null || grid === null) return;
  const columns = Number(grid.style.getPropertyValue('--grid-columns')) || 1;
  const position = Number(cell.getAttribute('aria-posinset'));
  const total = Number(cell.getAttribute('aria-setsize'));
  const next = gridTarget(event.key, position, columns, total);
  if (next === null) return;
  if (focus(grid.querySelector<HTMLElement>(`[aria-posinset="${String(next)}"] ${cardLink}`))) event.preventDefault();
}

/** Links einer Reihe, nur einer im Tab-Ablauf (der zuletzt fokussierte, sonst der erste). */
export function rovingLinks(row: HTMLElement | null, active: number): void {
  if (row === null) return;
  row.querySelectorAll<HTMLElement>(cardLink).forEach((link, i) => {
    link.tabIndex = i === active ? 0 : -1;
  });
}

/** `onKeyDown` einer Hub-Reihe. Gibt den neuen aktiven Index zurück (oder `null`). */
export function handleRowKey(event: KeyboardEvent<HTMLElement>): number | null {
  const target = event.target as HTMLElement;
  if (!target.matches(cardLink)) return null;
  const links = Array.from(event.currentTarget.querySelectorAll<HTMLElement>(cardLink));
  const next = rowTarget(event.key, links.indexOf(target), links.length);
  if (next === null) return null;
  event.preventDefault();
  focus(links[next]);
  return next;
}
