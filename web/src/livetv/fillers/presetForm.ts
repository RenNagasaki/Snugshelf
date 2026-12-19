import { normalizeTag } from '../clips/clipTags';
import { toInt, type FillerCondition, type FillerOrder, type FillerPresetInput, type FillerPresetView, type FillerRole, type MidRollMode } from '../model';

/** Limits of `FillerPresetService` and `FillerPreset.MaxNameLength` (server). */
export const presetLimits = {
  maxName: 200,
  minInterval: 5,
  maxInterval: 120,
  minClipCount: 1,
  maxClipCount: 10,
  maxSpacing: 120,
  defaultSpacing: 8,
} as const;

/** Roles that only take the condition `always` (`FillerPresetService.ApplyAsync`). */
const alwaysOnly: ReadonlySet<FillerRole> = new Set<FillerRole>(['midRoll', 'tail', 'fallback']);

export function takesCondition(role: FillerRole): boolean {
  return !alwaysOnly.has(role);
}

/** Inputs as typed; numbers stay text so an empty or wrong entry reaches {@link validate}. */
export interface PresetForm {
  readonly name: string;
  readonly role: FillerRole;
  readonly condition: FillerCondition;
  readonly midRollMode: MidRollMode;
  readonly intervalMinutes: string;
  readonly minSpacingMinutes: string;
  readonly clipCount: string;
  readonly order: FillerOrder;
  /** `''` = none. */
  readonly clipLibraryId: string;
  readonly clipTag: string;
}

export const newPresetForm: PresetForm = {
  name: '',
  role: 'preRoll',
  condition: 'always',
  midRollMode: 'chapters',
  intervalMinutes: '',
  minSpacingMinutes: String(presetLimits.defaultSpacing),
  clipCount: '1',
  order: 'shuffle',
  clipLibraryId: '',
  clipTag: '',
};

export function fromView(view: FillerPresetView): PresetForm {
  const interval = toInt(view.intervalMinutes);
  return {
    name: view.name,
    role: view.role,
    condition: view.condition,
    midRollMode: view.midRollMode ?? 'chapters',
    intervalMinutes: interval === null ? '' : String(interval),
    minSpacingMinutes: String(toInt(view.minSpacingMinutes)),
    clipCount: String(toInt(view.clipCount)),
    order: view.order,
    clipLibraryId: view.clipLibraryId ?? '',
    clipTag: view.clipTag ?? '',
  };
}

/** A role change sets the condition to `always` where the new role takes no other. */
export function withRole(form: PresetForm, role: FillerRole): PresetForm {
  return { ...form, role, condition: takesCondition(role) ? form.condition : 'always' };
}

const integer = (text: string): number | null => (/^\s*-?\d+\s*$/u.test(text) ? Number(text) : null);

const within = (text: string, min: number, max: number): boolean => {
  const value = integer(text);
  return value !== null && value >= min && value <= max;
};

/**
 * The request body. Mid-roll mode and interval only for `midRoll`; the tag normalized (blank = none); `version` only
 * when editing (the baseline's, sent back unchanged).
 */
export function toInput(form: PresetForm, version?: number | string): FillerPresetInput {
  const midRoll = form.role === 'midRoll';
  const tag = form.clipTag.trim() === '' ? null : (normalizeTag(form.clipTag) ?? form.clipTag);
  return {
    name: form.name.trim(),
    role: form.role,
    condition: form.condition,
    clipCount: Number(form.clipCount),
    order: form.order,
    ...(midRoll ? { midRollMode: form.midRollMode, intervalMinutes: Number(form.intervalMinutes) } : {}),
    minSpacingMinutes: Number(form.minSpacingMinutes),
    clipLibraryId: form.clipLibraryId === '' ? null : form.clipLibraryId,
    clipTag: tag,
    ...(version === undefined ? {} : { version }),
  };
}

export interface PresetError {
  /** The server's field name (`FieldError` of `FillerPresetService.ApplyAsync`). */
  readonly field: string;
  /** Text key in `livetv-filler.json`. */
  readonly key: string;
}

/** The first broken rule in the server's order, or null. */
export function validate(form: PresetForm): PresetError | null {
  const at = (field: string): PresetError => ({ field, key: `livetvFiller.invalid.${field}` });
  const name = form.name.trim();
  if (name.length === 0 || name.length > presetLimits.maxName) return at('name');
  if (!takesCondition(form.role) && form.condition !== 'always') return at('condition');
  if (!within(form.clipCount, presetLimits.minClipCount, presetLimits.maxClipCount)) return at('clipCount');
  if (form.role === 'midRoll' && !within(form.intervalMinutes, presetLimits.minInterval, presetLimits.maxInterval)) return at('intervalMinutes');
  if (!within(form.minSpacingMinutes, 0, presetLimits.maxSpacing)) return at('minSpacingMinutes');
  const hasTag = form.clipTag.trim() !== '';
  if (hasTag && normalizeTag(form.clipTag) === null) return at('clipTag');
  if (form.clipLibraryId === '' && !hasTag) return at('clipLibraryId');
  return null;
}

/**
 * Text key of a server 400 at `field`. The client rules catch the others first, so the server refuses the role only
 * while a channel uses the preset and the clip library only when the owner cannot use it.
 */
const serverKeys: Readonly<Record<string, string>> = {
  name: 'livetvFiller.invalid.name',
  role: 'livetvFiller.invalid.roleInUse',
  condition: 'livetvFiller.invalid.condition',
  clipCount: 'livetvFiller.invalid.clipCount',
  midRollMode: 'livetvFiller.invalid.midRollMode',
  intervalMinutes: 'livetvFiller.invalid.intervalMinutes',
  minSpacingMinutes: 'livetvFiller.invalid.minSpacingMinutes',
  clipTag: 'livetvFiller.invalid.clipTag',
  clipLibraryId: 'livetvFiller.invalid.clipLibraryAccess',
};

export function serverFieldKey(field: string): string | null {
  return Object.hasOwn(serverKeys, field) ? (serverKeys[field] ?? null) : null;
}
