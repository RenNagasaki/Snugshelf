import type { components } from '../api/schema.gen';

type Schemas = components['schemas'];

export type ChannelSummary = Schemas['ChannelSummary'];
export type ChannelView = Schemas['ChannelView'];
export type ChannelCreate = Schemas['ChannelCreate'];
export type ChannelPatch = Schemas['ChannelPatch'];
export type ProgramView = Schemas['ProgramView'];
export type GuideChannel = Schemas['GuideChannel'];
export type ScheduleView = Schemas['ScheduleView'];
export type ScheduleBlockView = Schemas['ScheduleBlockView'];
export type ScheduleEntryView = Schemas['ScheduleEntryView'];
export type ChannelFillerView = Schemas['ChannelFillerView'];
export type FillerPresetView = Schemas['FillerPresetView'];
export type FillerPresetInput = Schemas['FillerPresetInput'];
export type ClipPage = Schemas['ClipPage'];
export type ClipView = Schemas['ClipView'];
export type ClipTagCount = Schemas['ClipTagCount'];
export type LiveTvOptionsView = Schemas['LiveTvOptionsView'];
export type LiveTvProfileView = Schemas['LiveTvProfileView'];
export type LiveTvUserView = Schemas['LiveTvUserView'];
export type LogoResult = Schemas['LogoResult'];
export type ChannelAudioPinView = Schemas['ChannelAudioPinView'];
export type ChannelAudioPinInput = Schemas['ChannelAudioPinInput'];
export type ChannelAudioTracks = Schemas['ChannelAudioTracks'];
export type ChannelAudioTrack = Schemas['ChannelAudioTrack'];
export type ChannelAudioVersion = Schemas['ChannelAudioVersion'];

export type ChannelVisibility = Schemas['ChannelVisibility'];
export type ChannelPlayback = Schemas['ChannelPlayback'];
export type ChannelSubtitleRule = Schemas['ChannelSubtitleRule'];
export type LogoPosition = Schemas['LogoPosition'];
export type LogoMode = Schemas['LogoMode'];
export type FillerRole = Schemas['FillerRole'];
export type FillerCondition = Schemas['FillerCondition'];
export type FillerOrder = Schemas['FillerOrder'];
export type MidRollMode = NonNullable<Schemas['MidRollMode']>;
export type ScheduleSourceKind = Schemas['ScheduleSourceKind'];
export type ScheduleOrder = Schemas['ScheduleOrder'];
export type SchedulePlayMode = Schemas['SchedulePlayMode'];
export type DayOfWeek = Schemas['DayOfWeek'];
export type ProgramRole = Schemas['ProgramRole'];

/** Value lists in OpenAPI order: the API types them as enums but serves no list. */
export const channelVisibilities = ['private', 'allUsers', 'selected'] as const satisfies readonly ChannelVisibility[];
export const channelPlaybacks = ['default', 'clientStitching', 'liveHls'] as const satisfies readonly ChannelPlayback[];
export const subtitleRules = ['off', 'forced', 'language'] as const satisfies readonly ChannelSubtitleRule[];
export const logoPositions = ['topLeft', 'topRight', 'bottomLeft', 'bottomRight'] as const satisfies readonly LogoPosition[];
export const logoModes = ['always', 'intermittent'] as const satisfies readonly LogoMode[];
export const fillerRoles = ['preRoll', 'midRoll', 'postRoll', 'tail', 'fallback', 'ident'] as const satisfies readonly FillerRole[];
export const fillerConditions = ['always', 'kindChange', 'seriesChange'] as const satisfies readonly FillerCondition[];
export const fillerOrders = ['shuffle', 'random', 'chronological'] as const satisfies readonly FillerOrder[];
export const midRollModes = ['chapters', 'interval'] as const satisfies readonly MidRollMode[];
export const scheduleSourceKinds = ['movie', 'episode', 'season', 'show', 'playlist'] as const satisfies readonly ScheduleSourceKind[];
export const scheduleOrders = ['chronological', 'shuffle', 'random'] as const satisfies readonly ScheduleOrder[];
export const schedulePlayModes = ['one', 'count', 'duration', 'flood'] as const satisfies readonly SchedulePlayMode[];
export const daysOfWeek = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'] as const satisfies readonly DayOfWeek[];

/** Choices of `roundStartMinutes` (divisors of 60 the editor offers; the API accepts the field without a list). */
export const roundStartChoices = [5, 6, 10, 12, 15, 20, 30, 60] as const;

/** Integer fields arrive as `number | string` (int32/int64 in OpenAPI); compare and place only after this. */
export function toInt(value: number | string): number;
export function toInt(value: number | string | null | undefined): number | null;
export function toInt(value: number | string | null | undefined): number | null {
  if (value === null || value === undefined) return null;
  return Number(value);
}

/** Channels sorted by number, ties by name (the list, the guide and the management page). */
export function byNumber<T extends { readonly number: number | string; readonly name: string }>(channels: readonly T[]): T[] {
  return [...channels].sort((a, b) => toInt(a.number) - toInt(b.number) || a.name.localeCompare(b.name));
}

/** Search params of `/livetv/clips` (filters of `GET /clips`). */
export interface ClipTagsSearch {
  readonly libraryId?: string;
  readonly tag?: string;
  readonly q?: string;
}

/** Keeps only non-empty filters; the router parses `?tag=123` as a number, which stays the text `123`. */
export function parseClipTagsSearch(search: Record<string, unknown>): ClipTagsSearch {
  const pick = (key: keyof ClipTagsSearch) => {
    const raw = search[key];
    const value = typeof raw === 'number' ? String(raw) : raw;
    return typeof value === 'string' && value !== '' ? { [key]: value } : {};
  };
  return { ...pick('libraryId'), ...pick('tag'), ...pick('q') };
}

/** A folded group without item and with role `fallback` is padding: the UI calls it filler, its title is empty. */
export function isFillerOnly(program: Pick<ProgramView, 'itemId' | 'role'>): boolean {
  return program.itemId === null && program.role === 'fallback';
}
