import type { UserView } from '../api/client';
import type { components } from '../api/schema.gen';

export type UserPatch = components['schemas']['UserPatchRequest'];

/** Stufen der Altersfreigabe (`AgeRatingStages` im Server, D66), leer = keine Grenze. */
export const ageStages = [0, 6, 12, 16, 18] as const;

/** Auswahlwert ↔ `maxAge` der API (`''` = keine Grenze). */
export function maxAgeValue(maxAge: UserView['maxAge']): string {
  return maxAge === null ? '' : String(maxAge);
}

/** Body für `PATCH /users/{id}` aus dem Auswahlwert: `clearMaxAge` statt `null`, weil `null` „unverändert“ heißt. */
export function maxAgePatch(value: string): UserPatch {
  return value === '' ? { clearMaxAge: true } : { maxAge: Number(value) };
}

export const megabit = 1_000_000;

/** Feldwert eines Limits: `0` und `null` (unbegrenzt) als leeres Feld, `maxRemoteBitrate` in Mbit/s. */
export function limitValue(value: number | string | null | undefined, scale = 1): string {
  const n = value == null ? 0 : Number(value);
  return n > 0 ? String(n / scale) : '';
}

/** Ein Limit aus einem Feld: leer = `0` (unbegrenzt), negativ oder ungültig = `null`. */
function parseLimit(value: string, scale = 1): number | null {
  const trimmed = value.trim();
  if (trimmed === '') return 0;
  const n = Number(trimmed.replace(',', '.'));
  return Number.isFinite(n) && n >= 0 ? Math.round(n * scale) : null;
}

/**
 * Body für `PATCH /users/{id}` aus den Feldern (M-4): leer sendet `0` (unbegrenzt), nicht `null` (= unverändert),
 * `maxRemoteBitrate` kommt in Mbit/s und geht in bit/s. `null` bei einem negativen oder ungültigen Wert.
 */
export function limitsPatch(streams: string, transcodes: string, remoteMbit: string): UserPatch | null {
  const maxStreams = parseLimit(streams);
  const maxTranscodes = parseLimit(transcodes);
  const maxRemoteBitrate = parseLimit(remoteMbit, megabit);
  if (maxStreams === null || maxTranscodes === null || maxRemoteBitrate === null) return null;
  return { maxStreams, maxTranscodes, maxRemoteBitrate };
}

/** Body für das Kontingent der Behalten-Markierungen (M4, D39): leer = `0` (unbegrenzt), `null` bei ungültigem Wert. */
export function keepQuotaPatch(value: string): UserPatch | null {
  const maxKeepMarks = parseLimit(value);
  return maxKeepMarks === null ? null : { maxKeepMarks };
}

export type QuotaKind = 'movie' | 'show';

/** Like `RequestQuota` in Core: limit 1..1000, days 1..365. */
export const quotaBounds = { limit: { min: 1, max: 1000 }, days: { min: 1, max: 365 } } as const;

/** Field value of a request quota part, `''` without a quota. */
export function quotaValue(quota: UserView['movieQuota'], part: 'limit' | 'days'): string {
  return quota === null || quota === undefined ? '' : String(quota[part]);
}

/**
 * Body for `PATCH /users/{id}` from the quota fields of one kind: both empty clears the quota (`clearMovieQuota`), both
 * set within the bounds sets it, anything else is `null` (shown as `user.quota_invalid`).
 */
export function quotaPatch(kind: QuotaKind, limit: string, days: string): UserPatch | null {
  const l = limit.trim();
  const d = days.trim();
  if (l === '' && d === '') return kind === 'movie' ? { clearMovieQuota: true } : { clearShowQuota: true };
  const within = (text: string, bounds: { min: number; max: number }) => {
    const n = Number(text);
    return Number.isInteger(n) && n >= bounds.min && n <= bounds.max ? n : null;
  };
  const limitValue = within(l, quotaBounds.limit);
  const daysValue = within(d, quotaBounds.days);
  if (limitValue === null || daysValue === null) return null;
  const quota = { limit: limitValue, days: daysValue };
  return kind === 'movie' ? { movieQuota: quota } : { showQuota: quota };
}

export interface QuotaFields {
  readonly limit: string;
  readonly days: string;
}

/**
 * One Save for both request quotas: the body holds only the kinds whose fields differ from the stored quota, so saving
 * one kind sends the same body as `quotaPatch` of that kind. `null` when a changed kind is invalid, `{}` without change.
 */
export function quotasPatch(user: UserView, movie: QuotaFields, show: QuotaFields): UserPatch | null {
  let body: UserPatch = {};
  for (const [kind, fields, stored] of [
    ['movie', movie, user.movieQuota],
    ['show', show, user.showQuota],
  ] as const) {
    const changed = fields.limit.trim() !== quotaValue(stored, 'limit') || fields.days.trim() !== quotaValue(stored, 'days');
    if (!changed) continue;
    const part = quotaPatch(kind, fields.limit, fields.days);
    if (part === null) return null;
    body = { ...body, ...part };
  }
  return body;
}
