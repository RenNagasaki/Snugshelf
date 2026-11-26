import { ApiError, toProblem, type Problem } from '../api/problem';
import type { components } from '../api/schema.gen';

export type CleanupRuleView = components['schemas']['CleanupRuleView'];
export type CleanupRuleInput = components['schemas']['CleanupRuleInput'];
export type CleanupRuleTemplate = components['schemas']['CleanupRuleTemplate'];
export type CleanupConditionNode = components['schemas']['CleanupConditionNode'];
export type CleanupPreview = components['schemas']['CleanupPreview'];
export type CleanupPreviewItem = components['schemas']['CleanupPreviewItem'];
export type CleanupRunView = components['schemas']['CleanupRunView'];
export type CleanupCandidateView = components['schemas']['CleanupCandidateView'];
export type CleanupCandidatePage = components['schemas']['CleanupCandidatePage'];
export type KeepMarkView = components['schemas']['KeepMarkView'];
export type KeepRequest = components['schemas']['KeepRequest'];
export type TrashEntryView = components['schemas']['TrashEntryView'];
export type CleanupScope = components['schemas']['CleanupScope'];
export type CleanupAction = NonNullable<components['schemas']['CleanupAction']>;
export type CleanupUserSet = components['schemas']['CleanupUserSet'];
export type CleanupRunState = components['schemas']['CleanupRunState'];
export type CleanupRuleUser = components['schemas']['CleanupRuleUserView'];

/** `int64`/`int32` kommen aus dem Schema als `number | string`. */
export function toNumber(value: number | string | null | undefined): number {
  return value == null ? 0 : Number(value);
}

/** Werte aus den Enums des Servers (die API hat keine Liste dazu). */
export const cleanupActions: readonly CleanupAction[] = ['notifyOnly', 'moveToTrash', 'deleteViaArr', 'deleteFiles'];
export const cleanupScopes: readonly CleanupScope[] = ['movie', 'show', 'season', 'episode', 'mediaVersion'];
export const candidateStates = ['pending', 'kept', 'released', 'executing', 'deleted', 'failed'] as const;
/** `CleanupCandidate.ReleasedReason` (Data/Cleanup), Liste ohne API-Quelle. */
export const releasedReasons = ['rule', 'superseded', 'removed'] as const;
/** Endzustände eines Laufs: danach fehlen Dauer und Zähler im Event, Liste und Detail laden neu. */
export const terminalRunStates: ReadonlySet<string> = new Set<CleanupRunState>(['succeeded', 'failed', 'discarded', 'interrupted']);

/** Zeilen von `limit=500` ohne Cursor (Review M-8): genau so viele heißt „gekürzt“. */
export const listLimit = 500;

/**
 * Fehler mit den Erweiterungen von ProblemDetails (`path` bei `cleanup.rule.condition_invalid`, `libraries` bei
 * `cleanup.rule.history_baseline_missing`). `ApiError` aus `api/problem.ts` behält nur Status und Code.
 */
export class CleanupApiError extends ApiError {
  constructor(
    problem: Problem,
    readonly extensions: Readonly<Record<string, unknown>>,
  ) {
    super(problem);
  }
}

/** Wie `unwrap`, wirft aber `CleanupApiError` mit den Erweiterungen der Antwort. */
export function unwrapCleanup<T>(result: { data?: T; error?: unknown; response: Response }): T {
  if (result.error !== undefined || !result.response.ok) {
    const extensions = typeof result.error === 'object' && result.error !== null ? (result.error as Record<string, unknown>) : {};
    throw new CleanupApiError(toProblem(result.response.status, result.error), extensions);
  }
  return result.data as T;
}

export function errorCode(error: unknown): string | null {
  return error instanceof ApiError ? error.problem.code : null;
}

/** Pfad im Bedingungsbaum ohne Präfix `conditions.` (`children[1].op`, `""` = ganzer Baum), sonst `null`. */
export function problemPath(error: unknown): string | null {
  if (!(error instanceof CleanupApiError)) return null;
  const path = error.extensions.path;
  return typeof path === 'string' ? path : null;
}

/** Bibliotheken ohne `HistoryBaselineAt` aus der Antwort von `arm` (409 `cleanup.rule.history_baseline_missing`). */
export function problemLibraries(error: unknown): string[] {
  if (!(error instanceof CleanupApiError)) return [];
  const libraries = error.extensions.libraries;
  return Array.isArray(libraries) ? libraries.filter((l): l is string => typeof l === 'string') : [];
}

export interface PreviewGroups {
  readonly matched: readonly CleanupPreviewItem[];
  readonly kept: readonly CleanupPreviewItem[];
  readonly unknown: readonly CleanupPreviewItem[];
}

/** Ein Grund mit Punkt ist ein Code (`cleanup.arr_unavailable`), sonst ein Feld der tragenden Bedingung. */
export const isReasonCode = (reason: string) => reason.includes('.');

/**
 * Teilt die Vorschau in Treffer, von einer Markierung gehaltene (`keptBy`) und unbekannte (*arr nicht erreichbar, Platz
 * nicht messbar: Grund als Code). Der Server liefert sie in dieser Reihenfolge (`CleanupRuleService.PreviewAsync`).
 */
export function previewGroups(items: readonly CleanupPreviewItem[]): PreviewGroups {
  const kept = items.filter((i) => i.keptBy != null);
  const unknown = items.filter((i) => i.keptBy == null && i.reasons.some(isReasonCode));
  const matched = items.filter((i) => i.keptBy == null && !i.reasons.some(isReasonCode));
  return { matched, kept, unknown };
}

/** Abgelaufene Markierung (die Liste `/users/me/keeps` enthält sie). */
export function isExpired(keep: Pick<KeepMarkView, 'expiresAt'>, now: number): boolean {
  return keep.expiresAt != null && new Date(keep.expiresAt).getTime() <= now;
}

/** Gezählt wie `KeepService`: eigene Markierungen ohne `locked`, nicht abgelaufen. */
export function countedKeeps(keeps: readonly KeepMarkView[], now: number): number {
  return keeps.filter((k) => !k.locked && !isExpired(k, now)).length;
}

/** Ablauf aus `<input type=date>` (`yyyy-mm-dd`): Ende des Tages in der lokalen Zeit, sommerzeitfest, als UTC. */
export function endOfLocalDay(date: string): string | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date);
  if (match === null) return null;
  const [, y, m, d] = match;
  return new Date(Number(y), Number(m) - 1, Number(d), 23, 59, 59, 999).toISOString();
}

/** Heute lokal als `yyyy-mm-dd` für `min` des Datumsfelds. */
export function localToday(now: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${String(now.getFullYear())}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}
