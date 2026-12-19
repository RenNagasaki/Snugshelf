import type { components } from '../api/schema.gen';
import type { ArrInstanceView, ArrKind, ArrTestResult } from './arrInstances';

export type ArrRequestTargetView = components['schemas']['ArrRequestTargetView'];
export type ArrRequestTargetInput = components['schemas']['ArrRequestTargetInput'];
export type MinimumAvailability = NonNullable<components['schemas']['ArrMinimumAvailability']>;
export type SeriesType = NonNullable<components['schemas']['ArrSeriesType']>;

/** Values of `ArrMinimumAvailability` (Core); the API has no list of them. */
export const minimumAvailabilities: readonly MinimumAvailability[] = ['announced', 'inCinemas', 'released'];

/** Values of `ArrSeriesType` (Core); the API has no list of them. */
export const seriesTypes: readonly SeriesType[] = ['standard', 'daily', 'anime'];

/** Like `ArrRequestTarget.MaxNameLength` and `MaxRootFolderLength`. */
export const maxTargetNameLength = 200;
export const maxRootFolderLength = 2048;

export type TargetQuality = 'standard' | '4k';

const qualityOf = (target: Pick<ArrRequestTargetView, 'is4K'>): TargetQuality => (target.is4K ? '4k' : 'standard');

export interface TargetBadge {
  readonly quality: TargetQuality;
  readonly isDefault: boolean;
}

/** Text key of a badge: `Standard`, `Standard (Default)`, `4K`, `4K (Default)`. */
export function badgeKey(badge: TargetBadge): string {
  return `admin.integrations.badges.${badge.quality}${badge.isDefault ? 'Default' : ''}`;
}

/** One badge per quality the instance serves, standard first; it says "Default" when a target of it is the default. */
export function targetBadges(targets: readonly Pick<ArrRequestTargetView, 'is4K' | 'isDefault'>[]): TargetBadge[] {
  const qualities: TargetQuality[] = ['standard', '4k'];
  return qualities
    .filter((quality) => targets.some((t) => qualityOf(t) === quality))
    .map((quality) => ({ quality, isDefault: targets.some((t) => qualityOf(t) === quality && t.isDefault) }));
}

export interface DefaultWarning {
  readonly kind: ArrKind;
  readonly quality: TargetQuality;
  /** `warning`: requests of the kind have no target; `info`: 4K targets exist, none is the default. */
  readonly severity: 'warning' | 'info';
}

/**
 * Banners of the integrations page: a kind with instances but no standard default target is a warning; a kind with 4K
 * targets but no 4K default is only an info.
 */
export function defaultWarnings(instances: readonly Pick<ArrInstanceView, 'kind' | 'targets'>[]): DefaultWarning[] {
  const warnings: DefaultWarning[] = [];
  for (const kind of ['sonarr', 'radarr'] as const) {
    const ofKind = instances.filter((i) => i.kind === kind);
    if (ofKind.length === 0) continue;
    const targets = ofKind.flatMap((i) => i.targets);
    if (!targets.some((t) => !t.is4K && t.isDefault)) warnings.push({ kind, quality: 'standard', severity: 'warning' });
    if (targets.some((t) => t.is4K) && !targets.some((t) => t.is4K && t.isDefault)) warnings.push({ kind, quality: '4k', severity: 'info' });
  }
  return warnings;
}

/** Form state of a target. Empty texts mean "not chosen"; anime fields empty = the main profile and root folder. */
export interface TargetDraft {
  readonly name: string;
  readonly is4K: boolean;
  readonly isDefault: boolean;
  readonly qualityProfileId: string;
  readonly rootFolderPath: string;
  readonly tags: readonly number[];
  readonly minimumAvailability: MinimumAvailability;
  readonly seriesType: SeriesType;
  readonly seasonFolders: boolean;
  readonly animeQualityProfileId: string;
  readonly animeRootFolderPath: string;
  readonly animeTags: readonly number[];
  readonly searchOnAdd: boolean;
  readonly tagRequestsWithUser: boolean;
}

const idText = (id: number | string | null | undefined) => (id === null || id === undefined ? '' : String(id));
const ids = (list: readonly (number | string)[]) => list.map(Number);

/** A new target starts with the server defaults (`released`, `standard`, season folders and search on add on, user tag off). */
export function targetDraftFrom(target: ArrRequestTargetView | undefined): TargetDraft {
  return {
    name: target?.name ?? '',
    is4K: target?.is4K ?? false,
    isDefault: target?.isDefault ?? false,
    qualityProfileId: idText(target?.qualityProfileId),
    rootFolderPath: target?.rootFolderPath ?? '',
    tags: ids(target?.tags ?? []),
    minimumAvailability: target?.minimumAvailability ?? 'released',
    seriesType: target?.seriesType ?? 'standard',
    seasonFolders: target?.seasonFolders ?? true,
    animeQualityProfileId: idText(target?.animeQualityProfileId),
    animeRootFolderPath: target?.animeRootFolderPath ?? '',
    animeTags: ids(target?.animeTags ?? []),
    searchOnAdd: target?.searchOnAdd ?? true,
    tagRequestsWithUser: target?.tagRequestsWithUser ?? false,
  };
}

export type TargetField = 'name' | 'qualityProfileId' | 'rootFolderPath' | 'tags' | 'minimumAvailability' | 'seriesType';

export interface TargetError {
  readonly field: TargetField;
  /** API code, translated as `errors.<code>`. */
  readonly code: string;
}

/** Local check with the API codes (`ArrInstanceService`); the server stays authoritative and also checks the options live. */
export function validateTargetDraft(draft: TargetDraft, kind: ArrKind): TargetError[] {
  const errors: TargetError[] = [];
  const name = draft.name.trim();
  if (name.length === 0 || name.length > maxTargetNameLength) errors.push({ field: 'name', code: 'arr.target_name_invalid' });
  if (draft.qualityProfileId === '') errors.push({ field: 'qualityProfileId', code: 'arr.target_profile_invalid' });
  const root = draft.rootFolderPath.trim();
  if (root === '' || root.length > maxRootFolderLength) errors.push({ field: 'rootFolderPath', code: 'arr.target_root_invalid' });
  if (kind === 'radarr' && !minimumAvailabilities.includes(draft.minimumAvailability)) {
    errors.push({ field: 'minimumAvailability', code: 'arr.target_field_invalid' });
  }
  if (kind === 'sonarr' && !seriesTypes.includes(draft.seriesType)) errors.push({ field: 'seriesType', code: 'arr.target_field_invalid' });
  return errors;
}

/** Field of a server code, `null` = shown at the form. */
export function fieldOfTargetCode(code: string | null): TargetField | null {
  switch (code) {
    case 'arr.target_name_invalid':
    case 'arr.target_name_taken':
      return 'name';
    case 'arr.target_profile_invalid':
      return 'qualityProfileId';
    case 'arr.target_root_invalid':
      return 'rootFolderPath';
    case 'arr.target_tag_invalid':
      return 'tags';
    default:
      return null;
  }
}

const optionalId = (text: string) => (text === '' ? null : Number(text));

/**
 * Body of `POST`/`PUT` of a target: always complete, since an absent field takes its default. Fields of the other kind
 * stay `null` (`arr.target_field_invalid` otherwise); `version` only on change.
 */
export function toTargetInput(draft: TargetDraft, kind: ArrKind, version: number | string | null): ArrRequestTargetInput {
  const sonarr = kind === 'sonarr';
  return {
    name: draft.name.trim(),
    is4K: draft.is4K,
    isDefault: draft.isDefault,
    qualityProfileId: optionalId(draft.qualityProfileId),
    rootFolderPath: draft.rootFolderPath.trim(),
    tags: [...draft.tags],
    minimumAvailability: sonarr ? null : draft.minimumAvailability,
    seriesType: sonarr ? draft.seriesType : null,
    seasonFolders: sonarr ? draft.seasonFolders : null,
    animeQualityProfileId: sonarr ? optionalId(draft.animeQualityProfileId) : null,
    animeRootFolderPath: sonarr && draft.animeRootFolderPath.trim() !== '' ? draft.animeRootFolderPath.trim() : null,
    animeTags: sonarr ? [...draft.animeTags] : null,
    searchOnAdd: draft.searchOnAdd,
    tagRequestsWithUser: draft.tagRequestsWithUser,
    version,
  };
}

/**
 * The other quality this instance already serves while the draft has this one (D145: one instance keeps one quality of
 * a title at a time). `null` when the instance has no target of the other quality.
 */
export function otherQualityOnInstance(
  targets: readonly Pick<ArrRequestTargetView, 'id' | 'is4K'>[],
  draft: Pick<TargetDraft, 'is4K'>,
  editingId: string | null,
): TargetQuality | null {
  const other = targets.find((t) => t.id !== editingId && t.is4K !== draft.is4K);
  return other === undefined ? null : qualityOf(other);
}

export interface TargetOption {
  readonly value: string;
  readonly label: string;
  /** false: the stored value is missing from the last test (a dropped profile, tag or root folder). */
  readonly known: boolean;
}

/** Dropdown options from a successful test; a stored value that the test did not report stays in the list, marked. */
export function profileOptions(result: ArrTestResult | undefined, current: string): TargetOption[] {
  const options = (result?.qualityProfiles ?? []).map((p) => ({ value: String(p.id), label: p.name, known: true }));
  if (current !== '' && !options.some((o) => o.value === current)) options.push({ value: current, label: current, known: false });
  return options;
}

export function rootOptions(result: ArrTestResult | undefined, current: string): TargetOption[] {
  const options = (result?.rootFolders ?? []).map((f) => ({ value: f.path, label: f.path, known: true }));
  if (current !== '' && !options.some((o) => o.value === current)) options.push({ value: current, label: current, known: false });
  return options;
}

export function tagOptions(result: ArrTestResult | undefined, current: readonly number[]): TargetOption[] {
  const options = (result?.tags ?? []).map((t) => ({ value: String(t.id), label: t.label, known: true }));
  for (const id of current) {
    if (!options.some((o) => o.value === String(id))) options.push({ value: String(id), label: String(id), known: false });
  }
  return options;
}
