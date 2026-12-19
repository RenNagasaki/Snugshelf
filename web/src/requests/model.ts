import type { UserView } from '../api/client';
import { ApiError } from '../api/problem';
import type { components } from '../api/schema.gen';

export type RequestView = components['schemas']['RequestView'];
export type RequestPage = components['schemas']['RequestPage'];
export type RequestCreate = components['schemas']['RequestCreate'];
export type RequestDecision = components['schemas']['RequestDecision'];
export type RequestStatus = components['schemas']['MediaRequestStatus'];
export type RequestRightsView = components['schemas']['RequestRightsView'];
export type RequestTargetOptions = components['schemas']['RequestTargetOptions'];
export type DiscoverTitleView = components['schemas']['DiscoverTitleView'];
export type DiscoverSeasonView = components['schemas']['DiscoverSeasonView'];
export type Availability = components['schemas']['Availability'];
export type QualityAvailability = components['schemas']['QualityAvailability'];
export type QualityState = components['schemas']['QualityState'];
export type RequestKind = components['schemas']['DiscoverKind'];

/** Values of `MediaRequestStatus` (Core) in the order of the admin filter; the API has no list of them. */
export const requestStatuses: readonly RequestStatus[] = ['pending', 'approved', 'sent', 'available', 'failed', 'declined'];

/** Client event of the requests (`RequestChangedEvent` in Core), not part of OpenAPI. */
export const requestChangedEvent = 'request-changed';

export type Quality = 'standard' | 'uhd';

export const qualities: readonly Quality[] = ['standard', 'uhd'];

export const is4KOf = (quality: Quality): boolean => quality === 'uhd';

/** Like `VideoQuality.Is4K` in Core: a version without dimensions is not 4K. */
export function isUhdVersion(width: number | string | null, height: number | string | null): boolean {
  return (width !== null && Number(width) >= 3200) || (height !== null && Number(height) >= 2000);
}

export interface AvailabilityBadge {
  readonly quality: Quality;
  readonly state: Exclude<QualityState, 'none'>;
  /** 0..100, only while downloading with a known progress. */
  readonly percent: number | null;
}

/** Badges of a Discover card or title: one per quality whose state is not `none`, standard first. */
export function availabilityBadges(availability: Availability | null | undefined): AvailabilityBadge[] {
  if (availability === null || availability === undefined) return [];
  const badges: AvailabilityBadge[] = [];
  for (const quality of qualities) {
    const value = availability[quality];
    if (value.state === 'none') continue;
    const progress = value.progress === null || value.progress === undefined ? null : Number(value.progress);
    badges.push({
      quality,
      state: value.state,
      percent: value.state === 'downloading' && progress !== null && Number.isFinite(progress) ? Math.round(progress * 100) : null,
    });
  }
  return badges;
}

/** Text key of a badge, e.g. `requests.badges.uhd.downloading`. */
export const badgeKey = (badge: AvailabilityBadge): string => `requests.badges.${badge.quality}.${badge.state}`;

/** Effective request rights of a user as the server derives them (`RequestRights`): admins all, guests and disabled none. */
export interface UserRequestRights {
  readonly canRequest: boolean;
  readonly canRequest4K: boolean;
}

export function userRequestRights(user: UserView | undefined): UserRequestRights {
  if (user === undefined || user.isGuest || user.disabled) return { canRequest: false, canRequest4K: false };
  if (user.role === 'admin') return { canRequest: true, canRequest4K: true };
  return { canRequest: user.canRequest, canRequest4K: user.canRequest4K };
}

export interface QualityChoice {
  readonly quality: Quality;
  /** null = selectable; otherwise the text key why not. */
  readonly blocked: 'noTarget' | 'available' | 'requested' | null;
}

/** Why nothing is left to request in a quality: present (`available`), requested, or `null` when something is open. */
function closedBy(view: Pick<DiscoverTitleView, 'availability' | 'kind' | 'seasons'>, quality: Quality): 'available' | 'requested' | null {
  if (view.kind === 'movie') {
    const state = view.availability[quality].state;
    return state === 'available' ? 'available' : state === 'requested' || state === 'downloading' ? 'requested' : null;
  }
  const seasons = seasonChoices(view.seasons, quality);
  if (seasons.some((s) => s.blocked === null)) return null;
  return seasons.every((s) => s.blocked === 'available') ? 'available' : 'requested';
}

/**
 * Qualities of the dialog. 4K appears only with the right and a 4K default request target (work package "WebUI");
 * standard appears with the right and is blocked without a default request target. A quality with nothing left to
 * request (present or requested) is blocked too.
 */
export function qualityChoices(view: Pick<DiscoverTitleView, 'availability' | 'rights' | 'kind' | 'seasons'>): QualityChoice[] {
  const choices: QualityChoice[] = [];
  if (view.rights.canRequest) {
    choices.push({ quality: 'standard', blocked: view.rights.hasDefaultTarget ? closedBy(view, 'standard') : 'noTarget' });
  }
  if (view.rights.canRequest4K && view.rights.hasDefault4KTarget) {
    choices.push({ quality: 'uhd', blocked: closedBy(view, 'uhd') });
  }
  return choices;
}

/** First selectable quality, a preferred one first. */
export function initialQuality(choices: readonly QualityChoice[], preferred: Quality | undefined): Quality | null {
  const open = choices.filter((c) => c.blocked === null);
  return (open.find((c) => c.quality === preferred) ?? open[0])?.quality ?? null;
}

export interface SeasonChoice {
  readonly number: number;
  readonly name: string | null;
  readonly episodeCount: number;
  readonly airDate: string | null;
  readonly state: QualityState;
  /** Present or already requested in this quality: the checkbox is disabled. */
  readonly blocked: 'available' | 'requested' | null;
}

/** Seasons of a show in one quality: present ones and requested or downloading ones are disabled, partial ones stay open. */
export function seasonChoices(seasons: readonly DiscoverSeasonView[], quality: Quality): SeasonChoice[] {
  return [...seasons]
    .sort((a, b) => Number(a.number) - Number(b.number))
    .map((s) => {
      const state = s[quality];
      return {
        number: Number(s.number),
        name: s.name,
        episodeCount: Number(s.episodeCount),
        airDate: s.airDate,
        state,
        blocked: state === 'available' ? 'available' : state === 'requested' || state === 'downloading' ? 'requested' : null,
      };
    });
}

/** "All": every open season above 0, as the server reads it at request time; specials only when ticked by hand. */
export function allSeasons(choices: readonly SeasonChoice[]): number[] {
  return choices.filter((c) => c.blocked === null && c.number > 0).map((c) => c.number);
}

/** Toggles one season; blocked seasons never enter the selection. The result is sorted ascending. */
export function toggleSeason(selected: readonly number[], choices: readonly SeasonChoice[], season: number, on: boolean): number[] {
  const open = new Set(choices.filter((c) => c.blocked === null).map((c) => c.number));
  const next = new Set(selected.filter((n) => open.has(n)));
  if (on && open.has(season)) next.add(season);
  if (!on) next.delete(season);
  return [...next].sort((a, b) => a - b);
}

/** State of the "All" checkbox: checked when every season of `allSeasons` is selected and there is at least one. */
export function allChecked(selected: readonly number[], choices: readonly SeasonChoice[]): boolean {
  const all = allSeasons(choices);
  return all.length > 0 && all.every((n) => selected.includes(n));
}

/** Advanced choices; empty or undefined values mean "as the request target says". */
export interface AdvancedDraft {
  readonly targetId: string;
  readonly qualityProfileId: string;
  readonly rootFolderPath: string;
  readonly tags: readonly number[];
}

export interface RequestDraft {
  readonly kind: RequestKind;
  readonly catalogueId: string;
  readonly quality: Quality | null;
  readonly seasons: readonly number[];
  readonly advanced: AdvancedDraft | null;
}

/** Remaining quota of the kind, `null` = unlimited. */
export function quotaRemaining(rights: RequestRightsView, kind: RequestKind): number | null {
  const value = kind === 'movie' ? rights.movieQuotaRemaining : rights.showQuotaRemaining;
  return value === null ? null : Number(value);
}

/** What a request costs: movies count one, shows count their seasons (as Seerr). */
export function quotaCost(draft: Pick<RequestDraft, 'kind' | 'seasons'>): number {
  return draft.kind === 'movie' ? 1 : draft.seasons.length;
}

/**
 * Local check of the dialog with the API codes (`RequestService`); the server stays authoritative. An empty list means
 * the request can be sent.
 */
export function validateRequestDraft(draft: RequestDraft, view: Pick<DiscoverTitleView, 'availability' | 'rights' | 'kind' | 'seasons'>): string[] {
  const codes: string[] = [];
  const choice = qualityChoices(view).find((c) => c.quality === draft.quality);
  if (draft.quality === null || choice === undefined) {
    codes.push(draft.quality === 'uhd' && view.rights.canRequest4K ? 'media_request.no_target' : 'media_request.forbidden');
    return codes;
  }
  if (choice.blocked === 'noTarget' && (draft.advanced === null || draft.advanced.targetId === '')) codes.push('media_request.no_target');
  if (choice.blocked === 'available') codes.push('media_request.already_available');
  if (choice.blocked === 'requested') codes.push('media_request.duplicate');
  if (draft.advanced !== null && !view.rights.canRequestAdvanced) codes.push('media_request.advanced_forbidden');
  if (draft.kind === 'show') {
    const open = new Set(seasonChoices(view.seasons, draft.quality).filter((c) => c.blocked === null).map((c) => c.number));
    if (draft.seasons.length === 0 || draft.seasons.some((n) => !open.has(n))) codes.push('media_request.season_invalid');
  }
  const remaining = quotaRemaining(view.rights, draft.kind);
  if (remaining !== null && quotaCost(draft) > remaining) codes.push('media_request.quota_exceeded');
  return codes;
}

/** The stored values of a request target, used to send only what an advanced user changed. */
export type TargetDefaults = Pick<RequestTargetOptions, 'targetId' | 'isDefault' | 'qualityProfileId' | 'rootFolderPath' | 'tags'>;

const sortedIds = (ids: readonly (number | string)[]) => ids.map(Number).sort((x, y) => x - y);

function sameTags(a: readonly number[], b: readonly (number | string)[]): boolean {
  const left = sortedIds(a);
  const right = sortedIds(b);
  return left.length === right.length && left.every((v, i) => v === right[i]);
}

/**
 * Overrides of an advanced draft against its request target: only changed values are sent, `null` keeps the value of
 * the request target (stored request rows keep `null`, so a later edit of the request target applies).
 */
export function advancedOverrides(
  advanced: AdvancedDraft | null,
  target: TargetDefaults | undefined,
): Pick<RequestCreate, 'targetId' | 'qualityProfileId' | 'rootFolderPath' | 'tags'> {
  if (advanced === null || target === undefined || advanced.targetId === '') return {};
  const profile = advanced.qualityProfileId === '' ? null : Number(advanced.qualityProfileId);
  return {
    ...(target.isDefault ? {} : { targetId: target.targetId }),
    ...(profile !== null && profile !== Number(target.qualityProfileId) ? { qualityProfileId: profile } : {}),
    ...(advanced.rootFolderPath !== '' && advanced.rootFolderPath !== target.rootFolderPath ? { rootFolderPath: advanced.rootFolderPath } : {}),
    ...(sameTags(advanced.tags, target.tags) ? {} : { tags: [...advanced.tags] }),
  };
}

/** Body of `POST /requests`. */
export function toRequestCreate(draft: RequestDraft, target: TargetDefaults | undefined): RequestCreate {
  return {
    kind: draft.kind,
    catalogueId: draft.catalogueId,
    is4K: draft.quality === 'uhd',
    ...(draft.kind === 'show' ? { seasons: [...draft.seasons] } : {}),
    ...advancedOverrides(draft.advanced, target),
  };
}

/** Advanced draft that starts at a request target's stored values. */
export function advancedFrom(target: TargetDefaults | undefined): AdvancedDraft {
  return {
    targetId: target?.targetId ?? '',
    qualityProfileId: target === undefined ? '' : String(target.qualityProfileId),
    rootFolderPath: target?.rootFolderPath ?? '',
    tags: (target?.tags ?? []).map(Number),
  };
}

/**
 * Advanced draft of a stored request: its request target (the default when it is gone) with its own overrides, so
 * the approval form shows what would be sent.
 */
export function requestAdvanced(
  request: Pick<RequestView, 'targetId' | 'qualityProfileId' | 'rootFolderPath' | 'tags'>,
  targets: readonly TargetDefaults[] | undefined,
): AdvancedDraft {
  const own = targets?.find((x) => x.targetId === request.targetId);
  const base = advancedFrom(own ?? targets?.find((x) => x.isDefault));
  if (own === undefined) return base;
  return {
    targetId: base.targetId,
    qualityProfileId: request.qualityProfileId === null ? base.qualityProfileId : String(request.qualityProfileId),
    rootFolderPath: request.rootFolderPath ?? base.rootFolderPath,
    tags: request.tags === null ? base.tags : request.tags.map(Number),
  };
}

export type QueueAction ='approve' | 'decline' | 'retry' | 'cancel';

/**
 * Actions on a request (`RequestService`): approve and decline for pending and failed, retry for failed (admins); the
 * owner cancels pending and failed, an admin cancels any status.
 */
export function queueActions(status: RequestStatus, viewer: { readonly isAdmin: boolean; readonly isOwner: boolean }): QueueAction[] {
  const actions: QueueAction[] = [];
  const open = status === 'pending' || status === 'failed';
  if (viewer.isAdmin && open) actions.push('approve', 'decline');
  if (viewer.isAdmin && status === 'failed') actions.push('retry');
  if (viewer.isAdmin || (viewer.isOwner && open)) actions.push('cancel');
  return actions;
}

/** Shown status of a request: a sent request with a progress is downloading. */
export function displayStatus(request: Pick<RequestView, 'status' | 'progress'>): RequestStatus | 'downloading' {
  return request.status === 'sent' && request.progress !== null ? 'downloading' : request.status;
}

/** Progress in percent while downloading, else `null`. */
export function progressPercent(request: Pick<RequestView, 'status' | 'progress'>): number | null {
  if (displayStatus(request) !== 'downloading' || request.progress === null) return null;
  const value = Number(request.progress);
  return Number.isFinite(value) ? Math.round(value * 100) : null;
}

/** Seasons as text, e.g. `1, 3, 5`; `null` for movies. */
export function seasonList(seasons: RequestView['seasons']): string | null {
  return seasons === null ? null : [...seasons].map(Number).sort((a, b) => a - b).join(', ');
}

/** Body of `POST /requests/{id}/approve`: the version plus only the changed values. */
export function toDecision(
  request: Pick<RequestView, 'version' | 'seasons'>,
  advanced: AdvancedDraft | null,
  target: TargetDefaults | undefined,
  seasons: readonly number[] | null,
): RequestDecision {
  const before = request.seasons === null ? null : request.seasons.map(Number).sort((a, b) => a - b);
  const changedSeasons = seasons !== null && before !== null && (seasons.length !== before.length || seasons.some((n, i) => n !== before[i]));
  return { version: request.version, ...advancedOverrides(advanced, target), ...(changedSeasons ? { seasons: [...seasons] } : {}) };
}

/** Why a quick request ended in an error: the failed send of a created request, the local check, or the call. */
export type QuickErrorReason =
  | { readonly kind: 'failed'; readonly code: string | null }
  | { readonly kind: 'local'; readonly code: string }
  | { readonly kind: 'error'; readonly error: unknown };

/** What the request button shows after a send (quick request or the dialog's submit). */
export type QuickOutcome =
  | { readonly quality: Quality; readonly state: 'pending' | 'requested' | 'duplicate' | 'alreadyAvailable' }
  | { readonly quality: Quality; readonly state: 'error'; readonly reason: QuickErrorReason };

export const isDone = (outcome: QuickOutcome | null): boolean => outcome !== null && outcome.state !== 'error';

/** A created request: pending waits for approval, failed did not reach *arr, every other status is on its way. */
export function outcomeOfCreated(request: Pick<RequestView, 'status' | 'failureCode'>, quality: Quality): QuickOutcome {
  if (request.status === 'pending') return { quality, state: 'pending' };
  if (request.status === 'failed') return { quality, state: 'error', reason: { kind: 'failed', code: request.failureCode } };
  return { quality, state: 'requested' };
}

const duplicateCode = 'media_request.duplicate';
const alreadyAvailableCode = 'media_request.already_available';

function checkStateOf(code: string): 'duplicate' | 'alreadyAvailable' | null {
  return code === duplicateCode ? 'duplicate' : code === alreadyAvailableCode ? 'alreadyAvailable' : null;
}

/** A failed call: "already requested" and "already there" are states, everything else is an error. */
export function outcomeOfError(error: unknown, quality: Quality): QuickOutcome {
  const state = error instanceof ApiError ? checkStateOf(error.problem.code) : null;
  return state === null ? { quality, state: 'error', reason: { kind: 'error', error } } : { quality, state };
}

/** Codes of the local check (`validateRequestDraft`); the first one decides. */
export function outcomeOfLocal(codes: readonly string[], quality: Quality): QuickOutcome | null {
  const code = codes[0];
  if (code === undefined) return null;
  const state = checkStateOf(code);
  return state === null ? { quality, state: 'error', reason: { kind: 'local', code } } : { quality, state };
}

/** Text key of a done outcome, e.g. `requests.quick.uhd.requested`. */
export function outcomeKey(outcome: QuickOutcome & { readonly state: Exclude<QuickOutcome['state'], 'error'> }): string {
  return `requests.quick.${outcome.quality}.${outcome.state}`;
}

/** Draft of a quick request: the default request target, for shows every open season above 0 of the quality. */
export function quickDraft(view: Pick<DiscoverTitleView, 'kind' | 'catalogueId' | 'seasons'>, quality: Quality): RequestDraft {
  return {
    kind: view.kind,
    catalogueId: view.catalogueId,
    quality,
    seasons: view.kind === 'show' ? allSeasons(seasonChoices(view.seasons, quality)) : [],
    advanced: null,
  };
}

export interface MenuChoice {
  readonly quality: Quality;
  /** null = can be sent; otherwise the `qualityBlocked` key. */
  readonly blocked: QualityChoice['blocked'];
}

/**
 * Quick entries of the request menu: the qualities the caller offers; once the title detail is there, a quality the
 * dialog would not list is hidden and a blocked one carries its reason.
 */
export function menuChoices(offered: readonly Quality[], view: Pick<DiscoverTitleView, 'availability' | 'rights' | 'kind' | 'seasons'> | undefined): MenuChoice[] {
  const ordered = qualities.filter((q) => offered.includes(q));
  if (view === undefined) return ordered.map((quality) => ({ quality, blocked: null }));
  const choices = qualityChoices(view);
  return ordered.flatMap((quality) => {
    const choice = choices.find((c) => c.quality === quality);
    return choice === undefined ? [] : [{ quality, blocked: choice.blocked }];
  });
}

/** Qualities a Discover card offers: with the right, while the quality is not fully there or requested. */
export function cardOffer(rights: UserRequestRights, availability: Availability | null | undefined): Quality[] {
  const open = (quality: Quality) => {
    const state = availability?.[quality].state ?? 'none';
    return state === 'none' || state === 'partial';
  };
  return qualities.filter((q) => (q === 'uhd' ? rights.canRequest4K : rights.canRequest) && open(q));
}

/**
 * Qualities the item page offers: movies a quality without a local version of it, shows both (seasons may be missing;
 * the title detail refines the menu).
 */
export function itemOffer(rights: UserRequestRights, kind: RequestKind, versions: readonly { readonly width: number | string | null; readonly height: number | string | null }[]): Quality[] {
  const has = (uhd: boolean) => kind === 'movie' && versions.some((v) => isUhdVersion(v.width, v.height) === uhd);
  return qualities.filter((q) => (q === 'uhd' ? rights.canRequest4K && !has(true) : rights.canRequest && !has(false)));
}
