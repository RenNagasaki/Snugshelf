import type { components } from '../api/schema.gen';
import { ApiError, toProblem } from '../api/problem';
import type { ImportSourceView } from './model';

/** DTOs der manuellen Zuordnung (`ImportMatchEndpoints`, D49, D104). */
export type ImportSourceItemView = components['schemas']['ImportSourceItemView'];
export type ImportSourceItemPage = components['schemas']['ImportSourceItemPage'];
export type ManualMatchAssignment = components['schemas']['ManualMatchAssignment'];
export type ImportMatchStatus = components['schemas']['ImportMatchStatus'];
export type ImportMatchedBy = components['schemas']['ImportMatchedBy'];
type ItemCard = components['schemas']['ItemCard'];

/** Höchstens so viele Zuordnungen nimmt `POST …/items/match` (Server `ImportMatchService.MaxBatch`). */
export const maxBatch = 500;

/** Seitengröße der Liste (Server: Standard 100, höchstens 500). */
export const pageSize = 100;

/** Filter der Liste, `''` = alle. Standard: nur offene (`unmatched`). */
export interface ItemFilter {
  readonly status: ImportMatchStatus | '';
  readonly matchedBy: ImportMatchedBy | '';
}

export const defaultFilter: ItemFilter = { status: 'unmatched', matchedBy: '' };

export const matchStatuses: readonly ImportMatchStatus[] = ['unmatched', 'conflict', 'matched'];
export const matchedByValues: readonly ImportMatchedBy[] = ['auto', 'manual'];

/**
 * Enum-Werte im Query bindet der Server in PascalCase (`status=Unmatched`), die OpenAPI nennt sie aber klein wie im
 * JSON. Der Typ bleibt deshalb der der OpenAPI, der Wert ist der für den Server.
 */
export function queryEnum<T extends string>(value: T): T {
  return (value.charAt(0).toUpperCase() + value.slice(1)) as T;
}

/** Query für `GET …/items`: nur gesetzte Filter, Cursor der vorigen Seite. */
export function itemQuery(filter: ItemFilter, cursor: string | null) {
  return {
    limit: pageSize,
    ...(filter.status === '' ? {} : { status: queryEnum(filter.status) }),
    ...(filter.matchedBy === '' ? {} : { matchedBy: queryEnum(filter.matchedBy) }),
    ...(cursor === null ? {} : { cursor }),
  };
}

/** Snugshelf-Bibliotheken, auf die die Quell-Bibliothek eines Quell-Items abgebildet ist (Ziel einer Zuordnung). */
export function targetLibraries(source: ImportSourceView, sourceLibraryKey: string): ReadonlySet<string> {
  return new Set(source.libraries.filter((l) => l.sourceLibraryKey === sourceLibraryKey).map((l) => l.libraryId));
}

/** Treffer der Suche, die als Ziel taugen: gleiche Art, in einer abgebildeten Bibliothek (der Server prüft erneut). */
export function eligibleResults(results: readonly ItemCard[], row: ImportSourceItemView, libraries: ReadonlySet<string>): ItemCard[] {
  return results.filter((r) => r.kind === row.kind && libraries.has(r.libraryId));
}

/** Ob ein Quell-Item eine manuelle Zuordnung hat, die sich lösen lässt (`DELETE …/match`). */
export function canRelease(row: ImportSourceItemView): boolean {
  return row.matchedBy === 'manual';
}

/** Ob „bewusst ohne Treffer“ etwas ändert (schon `Unmatched`/`Manual` → nein). */
export function canMarkNoMatch(row: ImportSourceItemView): boolean {
  return !(row.status === 'unmatched' && row.matchedBy === 'manual');
}

/** Ergebnis der Mehrfachauswahl für eine Sammel-Aktion. */
export interface BatchPlan {
  readonly items: ManualMatchAssignment[];
  /** Ausgewählte, die dabei wegfallen (kein oder mehr als ein Vorschlag, schon gematcht). */
  readonly skipped: number;
}

/**
 * „Vorschläge bestätigen“: nur Quell-Items mit genau einem Vorschlag (mehrere muss der Admin einzeln wählen), nur
 * nicht gematchte (der Server schlägt nur für diese vor).
 */
export function confirmSuggestions(rows: readonly ImportSourceItemView[]): BatchPlan {
  const items = rows
    .filter((r) => r.status !== 'matched' && r.suggestions.length === 1)
    .map((r) => ({ sourceItemId: r.id, itemId: r.suggestions[0] ?? null }));
  return { items, skipped: rows.length - items.length };
}

/** „Bewusst ohne Treffer“ für die Auswahl, ohne die, die es schon sind. */
export function markNoMatch(rows: readonly ImportSourceItemView[]): BatchPlan {
  const items = rows.filter(canMarkNoMatch).map((r) => ({ sourceItemId: r.id, itemId: null }));
  return { items, skipped: rows.length - items.length };
}

/** Fehler eines Eintrags der Sammel-Route (`ManualMatchBatchError`). */
export interface BatchEntryError {
  readonly sourceItemId: string;
  readonly code: string;
}

/** 400 `import.batch_invalid` mit `errors` je Eintrag: alles oder nichts, angewandt wurde nichts. */
export class BatchMatchError extends ApiError {
  constructor(
    status: number,
    code: string,
    readonly errors: readonly BatchEntryError[],
  ) {
    super({ status, code });
    this.name = 'BatchMatchError';
  }
}

/** Liest `errors` aus der Problem-Antwort der Sammel-Route, unbrauchbare Einträge fallen weg. */
export function parseBatchErrors(error: unknown): BatchEntryError[] {
  if (typeof error !== 'object' || error === null) return [];
  const list = (error as Record<string, unknown>).errors;
  if (!Array.isArray(list)) return [];
  return list.flatMap((entry: unknown) => {
    if (typeof entry !== 'object' || entry === null) return [];
    const { sourceItemId, code } = entry as Record<string, unknown>;
    return typeof sourceItemId === 'string' && typeof code === 'string' ? [{ sourceItemId, code }] : [];
  });
}

/** Fehler der Sammel-Route als Ausnahme: mit Einträgen als {@link BatchMatchError}, sonst wie `unwrap`. */
export function batchError(status: number, error: unknown): ApiError {
  const problem = toProblem(status, error);
  const errors = parseBatchErrors(error);
  return errors.length > 0 ? new BatchMatchError(status, problem.code, errors) : new ApiError(problem);
}

/** Auswahl nach einem Seitenwechsel oder Neuladen: nur Ids, die noch in der Liste stehen. */
export function keepSelected(selected: ReadonlySet<string>, rows: readonly ImportSourceItemView[]): Set<string> {
  const present = new Set(rows.map((r) => r.id));
  return new Set([...selected].filter((id) => present.has(id)));
}
