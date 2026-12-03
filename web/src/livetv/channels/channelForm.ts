import {
  channelPlaybacks,
  channelVisibilities,
  logoModes,
  logoPositions,
  subtitleRules,
  toInt,
  type ChannelCreate,
  type ChannelPatch,
  type ChannelPlayback,
  type ChannelSubtitleRule,
  type ChannelView,
  type ChannelVisibility,
  type LiveTvOptionsView,
  type LogoMode,
  type LogoPosition,
} from '../model';

/** Limits of `LiveTvChannelService.Validate` (`Channel.MaxNameLength`, `MaxDescriptionLength`). */
export const maxChannelName = 200;
export const maxChannelDescription = 2000;

/** Fields `ChannelPatch.clear` may name (`ChannelClearableFields`); `timeZone` and `number` are not among them. */
export const clearableFields = ['description', 'roundStartMinutes', 'lowProfileKey', 'audioLanguage', 'subtitleLanguage'] as const;
export type ClearableField = (typeof clearableFields)[number];

/** Input state of the channel form; `''` is an empty input (nothing sent on create, `clear` on edit when clearable). */
export interface ChannelForm {
  readonly name: string;
  readonly number: string;
  readonly description: string;
  readonly visibility: ChannelVisibility;
  readonly memberIds: readonly string[];
  readonly playback: ChannelPlayback;
  readonly timeZone: string;
  readonly roundStartMinutes: string;
  readonly profileKey: string;
  readonly lowProfileKey: string;
  readonly audioLanguage: string;
  readonly subtitleRule: ChannelSubtitleRule;
  readonly subtitleLanguage: string;
  readonly logoPosition: LogoPosition;
  readonly logoMode: LogoMode;
  readonly ownerUserId: string;
}

/** A client rule that failed: the server's field path and the text key. */
export interface FormError {
  readonly field: string;
  readonly key: string;
}

const text = (value: string | null) => value ?? '';
const int = (value: number | string | null) => {
  const n = toInt(value);
  return n === null ? '' : String(n);
};

/** Empty create form: the first profile, the server's time zone (empty), private, playback as the server default. */
export function newChannelForm(options: Pick<LiveTvOptionsView, 'profiles'> | undefined, ownerUserId: string): ChannelForm {
  return {
    name: '',
    number: '',
    description: '',
    visibility: channelVisibilities[0],
    memberIds: [],
    playback: channelPlaybacks[0],
    timeZone: '',
    roundStartMinutes: '',
    profileKey: options?.profiles[0]?.key ?? '',
    lowProfileKey: '',
    audioLanguage: '',
    subtitleRule: subtitleRules[0],
    subtitleLanguage: '',
    logoPosition: logoPositions[0],
    logoMode: logoModes[0],
    ownerUserId,
  };
}

export function fromView(view: ChannelView): ChannelForm {
  return {
    name: view.name,
    number: int(view.number),
    description: text(view.description),
    visibility: view.visibility,
    memberIds: [...view.memberIds],
    playback: view.playback,
    timeZone: view.timeZone,
    roundStartMinutes: int(view.roundStartMinutes),
    profileKey: view.profileKey,
    lowProfileKey: text(view.lowProfileKey),
    audioLanguage: text(view.audioLanguage),
    subtitleRule: view.subtitleRule,
    subtitleLanguage: text(view.subtitleLanguage),
    logoPosition: view.logoPosition,
    logoMode: view.logoMode,
    ownerUserId: view.ownerUserId,
  };
}

const filled = (value: string) => value.trim() !== '';

/** `ChannelCreate` with exactly the filled fields; members only for `selected`. */
export function toCreate(form: ChannelForm): ChannelCreate {
  const body: ChannelCreate = {
    name: form.name.trim(),
    visibility: form.visibility,
    playback: form.playback,
    profileKey: form.profileKey,
    subtitleRule: form.subtitleRule,
    logoPosition: form.logoPosition,
    logoMode: form.logoMode,
  };
  if (filled(form.number)) body.number = Number(form.number);
  if (filled(form.description)) body.description = form.description.trim();
  if (form.visibility === 'selected' && form.memberIds.length > 0) body.memberIds = [...form.memberIds];
  if (filled(form.timeZone)) body.timeZone = form.timeZone;
  if (filled(form.roundStartMinutes)) body.roundStartMinutes = Number(form.roundStartMinutes);
  if (filled(form.lowProfileKey)) body.lowProfileKey = form.lowProfileKey;
  if (filled(form.audioLanguage)) body.audioLanguage = form.audioLanguage;
  if (filled(form.subtitleLanguage)) body.subtitleLanguage = form.subtitleLanguage;
  return body;
}

const sameSet = (a: readonly string[], b: readonly string[]) => {
  const set = new Set(a);
  return set.size === new Set(b).size && b.every((x) => set.has(x));
};

/**
 * `ChannelPatch` against the baseline: its `version`, only changed fields, every emptied clearable field in `clear`
 * (never set and cleared together). `directory` is the editor user directory: members go out only when the checked
 * set changed and the directory is known, reduced to the ids in it (disabled users are refused by the server).
 */
export function toPatch(baseline: ChannelView, form: ChannelForm, directory: ReadonlySet<string> | null): ChannelPatch {
  const body: ChannelPatch = { version: baseline.version };
  const clear: ClearableField[] = [];
  const before = fromView(baseline);
  if (form.name.trim() !== before.name) body.name = form.name.trim();
  if (filled(form.number) && Number(form.number) !== toInt(baseline.number)) body.number = Number(form.number);
  if (form.visibility !== before.visibility) body.visibility = form.visibility;
  if (form.playback !== before.playback) body.playback = form.playback;
  if (filled(form.timeZone) && form.timeZone !== before.timeZone) body.timeZone = form.timeZone;
  if (form.profileKey !== before.profileKey) body.profileKey = form.profileKey;
  if (form.subtitleRule !== before.subtitleRule) body.subtitleRule = form.subtitleRule;
  if (form.logoPosition !== before.logoPosition) body.logoPosition = form.logoPosition;
  if (form.logoMode !== before.logoMode) body.logoMode = form.logoMode;
  if (form.ownerUserId !== before.ownerUserId) body.ownerUserId = form.ownerUserId;
  if (directory !== null && !sameSet(form.memberIds, before.memberIds)) body.memberIds = form.memberIds.filter((id) => directory.has(id));

  const clearable = (field: ClearableField, value: string, set: (value: string) => void) => {
    const trimmed = value.trim();
    if (trimmed === before[field]) return;
    if (trimmed === '') clear.push(field);
    else set(trimmed);
  };
  clearable('description', form.description, (v) => (body.description = v));
  clearable('roundStartMinutes', form.roundStartMinutes, (v) => (body.roundStartMinutes = Number(v)));
  clearable('lowProfileKey', form.lowProfileKey, (v) => (body.lowProfileKey = v));
  clearable('audioLanguage', form.audioLanguage, (v) => (body.audioLanguage = v));
  clearable('subtitleLanguage', form.subtitleLanguage, (v) => (body.subtitleLanguage = v));
  if (clear.length > 0) body.clear = clear;
  return body;
}

/** Whether `toPatch` would change anything (only `version` otherwise). */
export function hasChanges(patch: ChannelPatch): boolean {
  return Object.keys(patch).some((key) => key !== 'version');
}

/** Client rules in the order of `LiveTvChannelService.Validate`; `edit` also requires the number. */
export function validateChannel(form: ChannelForm, mode: 'create' | 'edit'): FormError | null {
  const name = form.name.trim();
  if (name.length === 0 || name.length > maxChannelName) return { field: 'name', key: 'livetv.channel.errors.name' };
  if (form.description.trim().length > maxChannelDescription) return { field: 'description', key: 'livetv.channel.errors.description' };
  if (mode === 'edit' && !filled(form.number)) return { field: 'number', key: 'livetv.channel.errors.number' };
  if (filled(form.number) && !(Number.isInteger(Number(form.number)) && Number(form.number) >= 1)) return { field: 'number', key: 'livetv.channel.errors.number' };
  if (!filled(form.profileKey)) return { field: 'profileKey', key: 'livetv.channel.errors.profile' };
  if (form.subtitleRule === 'language' && !filled(form.subtitleLanguage)) return { field: 'subtitleLanguage', key: 'livetv.channel.errors.subtitleLanguage' };
  return null;
}
