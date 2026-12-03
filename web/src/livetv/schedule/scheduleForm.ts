import {
  toInt,
  type ChannelFillerView,
  type DayOfWeek,
  type FillerRole,
  type ScheduleBlockView,
  type ScheduleEntryView,
  type ScheduleOrder,
  type SchedulePlayMode,
  type ScheduleSourceKind,
  type ScheduleView,
} from '../model';

/** Limits of `ScheduleValidator` and the entities (`ScheduleBlock.MaxNameLength`, `ScheduleEntry.MaxCustomTitleLength`). */
export const scheduleLimits = {
  maxBlocks: 100,
  maxEntriesPerBlock: 100,
  maxBlockName: 200,
  maxCustomTitle: 200,
  minCount: 1,
  maxCount: 100,
  minDuration: 5,
  maxDuration: 1440,
  minRepeat: 1,
  maxRepeat: 1000,
} as const;

export interface FillerForm {
  readonly role: FillerRole;
  readonly fillerPresetId: string;
}

/** Input state of one entry ("slot" in the UI); numbers as input text, `''` = empty. */
export interface EntryForm {
  /** React key only; never sent. */
  readonly key: string;
  readonly id: string | null;
  readonly sourceKind: ScheduleSourceKind;
  readonly sourceItemId: string | null;
  readonly sourcePlaylistId: string | null;
  readonly sourceTitle: string | null;
  readonly sourceForbidden: boolean;
  readonly order: ScheduleOrder;
  readonly playMode: SchedulePlayMode;
  readonly count: string;
  readonly durationMinutes: string;
  /** `HH:mm`, `''` = none. */
  readonly fixedStartLocal: string;
  readonly minRepeatDistance: string;
  readonly customTitle: string;
  readonly keepMultiPartTogether: boolean;
}

export interface BlockForm {
  readonly key: string;
  readonly id: string | null;
  readonly name: string;
  readonly days: readonly DayOfWeek[];
  /** `HH:mm`. */
  readonly startLocal: string;
  readonly entries: readonly EntryForm[];
  readonly fillers: readonly FillerForm[];
}

export interface ScheduleForm {
  readonly version: number | string;
  readonly fillers: readonly FillerForm[];
  readonly blocks: readonly BlockForm[];
}

/** A failed client rule with the server's field path (`blocks[0].entries[1].count`) and the text key. */
export interface ScheduleError {
  readonly field: string;
  readonly key: string;
}

let nextKey = 0;
export const newKey = (): string => `k${String(++nextKey)}`;

const int = (value: number | string | null) => {
  const n = toInt(value);
  return n === null ? '' : String(n);
};

/** `HH:mm:ss` of the API to the `HH:mm` of a time input. */
export const toInputTime = (value: string | null): string => (value === null ? '' : value.slice(0, 5));

/** `HH:mm` of a time input to the OpenAPI `time` (`HH:mm:00`). */
export const toApiTime = (value: string): string => (value.length === 5 ? `${value}:00` : value);

const fillersFrom = (fillers: readonly ChannelFillerView[]): FillerForm[] => fillers.map((f) => ({ role: f.role, fillerPresetId: f.fillerPresetId }));

function entryFrom(entry: ScheduleEntryView): EntryForm {
  return {
    key: entry.id ?? newKey(),
    id: entry.id,
    sourceKind: entry.sourceKind,
    sourceItemId: entry.sourceItemId,
    sourcePlaylistId: entry.sourcePlaylistId,
    sourceTitle: entry.sourceTitle ?? null,
    sourceForbidden: entry.sourceForbidden,
    order: entry.order,
    playMode: entry.playMode,
    count: int(entry.count),
    durationMinutes: int(entry.durationMinutes),
    fixedStartLocal: toInputTime(entry.fixedStartLocal),
    minRepeatDistance: int(entry.minRepeatDistance),
    customTitle: entry.customTitle ?? '',
    keepMultiPartTogether: entry.keepMultiPartTogether,
  };
}

function blockFrom(block: ScheduleBlockView): BlockForm {
  return {
    key: block.id ?? newKey(),
    id: block.id,
    name: block.name ?? '',
    days: [...block.days],
    startLocal: toInputTime(block.startLocal),
    entries: block.entries.map(entryFrom),
    fillers: fillersFrom(block.fillers),
  };
}

export function fromView(view: ScheduleView): ScheduleForm {
  return { version: view.version, fillers: fillersFrom(view.fillers), blocks: view.blocks.map(blockFrom) };
}

const intOrNull = (value: string): number | null => (value.trim() === '' ? null : Number(value));

function entryView(entry: EntryForm): ScheduleEntryView {
  return {
    id: entry.id,
    sourceKind: entry.sourceKind,
    sourceItemId: entry.sourceItemId,
    sourcePlaylistId: entry.sourcePlaylistId,
    order: entry.order,
    playMode: entry.playMode,
    count: intOrNull(entry.count),
    durationMinutes: intOrNull(entry.durationMinutes),
    fixedStartLocal: entry.fixedStartLocal === '' ? null : toApiTime(entry.fixedStartLocal),
    minRepeatDistance: intOrNull(entry.minRepeatDistance),
    customTitle: entry.customTitle.trim() === '' ? null : entry.customTitle,
    keepMultiPartTogether: entry.keepMultiPartTogether,
    sourceTitle: entry.sourceTitle,
    sourceForbidden: entry.sourceForbidden,
  };
}

/** The `PUT` body: a full replace with kept ids, new blocks and entries with `null` ids, the version as opened. */
export function toView(form: ScheduleForm): ScheduleView {
  return {
    version: form.version,
    fillers: form.fillers.map((f) => ({ ...f })),
    blocks: form.blocks.map((b) => ({
      id: b.id,
      name: b.name.trim() === '' ? null : b.name,
      days: [...b.days],
      startLocal: toApiTime(b.startLocal),
      entries: b.entries.map(entryView),
      fillers: b.fillers.map((f) => ({ ...f })),
    })),
  };
}

export const allDays: readonly DayOfWeek[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'];

export function newBlock(): BlockForm {
  return { key: newKey(), id: null, name: '', days: [...allDays], startLocal: '00:00', entries: [], fillers: [] };
}

export function newEntry(): EntryForm {
  return {
    key: newKey(),
    id: null,
    sourceKind: 'movie',
    sourceItemId: null,
    sourcePlaylistId: null,
    sourceTitle: null,
    sourceForbidden: false,
    order: 'chronological',
    playMode: 'one',
    count: '',
    durationMinutes: '',
    fixedStartLocal: '',
    minRepeatDistance: '',
    customTitle: '',
    keepMultiPartTogether: false,
  };
}

const keepsMultiPart = (kind: ScheduleSourceKind) => kind === 'season' || kind === 'show';

/** Another kind drops the source (its id belongs to the old kind) and `keepMultiPartTogether` outside season and show. */
export function withKind(entry: EntryForm, sourceKind: ScheduleSourceKind): EntryForm {
  if (sourceKind === entry.sourceKind) return entry;
  return {
    ...entry,
    sourceKind,
    sourceItemId: null,
    sourcePlaylistId: null,
    sourceTitle: null,
    keepMultiPartTogether: keepsMultiPart(sourceKind) && entry.keepMultiPartTogether,
  };
}

/** `count` only for `count`, `durationMinutes` only for `duration`. */
export function withPlayMode(entry: EntryForm, playMode: SchedulePlayMode): EntryForm {
  return {
    ...entry,
    playMode,
    count: playMode === 'count' ? entry.count : '',
    durationMinutes: playMode === 'duration' ? entry.durationMinutes : '',
  };
}

/** `minRepeatDistance` only for `random`. */
export function withOrder(entry: EntryForm, order: ScheduleOrder): EntryForm {
  return { ...entry, order, minRepeatDistance: order === 'random' ? entry.minRepeatDistance : '' };
}

/** The chosen source of the entry's kind (a playlist id for `playlist`, an item id otherwise). */
export function withSource(entry: EntryForm, id: string, title: string): EntryForm {
  return entry.sourceKind === 'playlist'
    ? { ...entry, sourcePlaylistId: id, sourceItemId: null, sourceTitle: title }
    : { ...entry, sourceItemId: id, sourcePlaylistId: null, sourceTitle: title };
}

/** Moves the element at `index` by `by` places; out of range leaves the list as it is. */
export function move<T>(list: readonly T[], index: number, by: number): T[] {
  const target = index + by;
  if (target < 0 || target >= list.length) return [...list];
  const copy = [...list];
  const [item] = copy.splice(index, 1);
  if (item !== undefined) copy.splice(target, 0, item);
  return copy;
}

const outside = (value: string, min: number, max: number) => {
  const n = Number(value);
  return value.trim() === '' || !Number.isInteger(n) || n < min || n > max;
};

const path = (parent: string, index: number) => `${parent}[${String(index)}]`;

function fillerError(scope: string, fillers: readonly FillerForm[]): ScheduleError | null {
  const roles = new Set<FillerRole>();
  for (let f = 0; f < fillers.length; f++) {
    const filler = fillers[f];
    if (filler === undefined) continue;
    if (roles.has(filler.role)) return { field: `${path(scope, f)}.role`, key: 'livetv.schedule.errors.fillerRole' };
    roles.add(filler.role);
    if (filler.fillerPresetId === '') return { field: `${path(scope, f)}.fillerPresetId`, key: 'livetv.schedule.errors.fillerPreset' };
  }
  return null;
}

function entryError(at: string, entry: EntryForm): ScheduleError | null {
  const { maxCount, minCount, maxDuration, minDuration, maxRepeat, minRepeat, maxCustomTitle } = scheduleLimits;
  if (entry.sourceKind === 'playlist') {
    if (entry.sourcePlaylistId === null) return { field: `${at}.sourcePlaylistId`, key: 'livetv.schedule.errors.source' };
    if (entry.sourceItemId !== null) return { field: `${at}.sourceItemId`, key: 'livetv.schedule.errors.source' };
  } else {
    if (entry.sourceItemId === null) return { field: `${at}.sourceItemId`, key: 'livetv.schedule.errors.source' };
    if (entry.sourcePlaylistId !== null) return { field: `${at}.sourcePlaylistId`, key: 'livetv.schedule.errors.source' };
  }
  if (entry.playMode === 'count') {
    if (outside(entry.count, minCount, maxCount)) return { field: `${at}.count`, key: 'livetv.schedule.errors.count' };
  } else if (entry.count.trim() !== '') {
    return { field: `${at}.count`, key: 'livetv.schedule.errors.countMode' };
  }
  if (entry.playMode === 'duration') {
    if (outside(entry.durationMinutes, minDuration, maxDuration)) return { field: `${at}.durationMinutes`, key: 'livetv.schedule.errors.duration' };
  } else if (entry.durationMinutes.trim() !== '') {
    return { field: `${at}.durationMinutes`, key: 'livetv.schedule.errors.durationMode' };
  }
  if (entry.minRepeatDistance.trim() !== '') {
    if (entry.order !== 'random') return { field: `${at}.minRepeatDistance`, key: 'livetv.schedule.errors.repeatOrder' };
    if (outside(entry.minRepeatDistance, minRepeat, maxRepeat)) return { field: `${at}.minRepeatDistance`, key: 'livetv.schedule.errors.repeat' };
  }
  if (entry.customTitle.length > maxCustomTitle) return { field: `${at}.customTitle`, key: 'livetv.schedule.errors.customTitle' };
  return null;
}

/** The client rules of `ScheduleValidator` in its document order; the first error or `null`. */
export function validate(form: ScheduleForm): ScheduleError | null {
  const { maxBlocks, maxEntriesPerBlock, maxBlockName } = scheduleLimits;
  if (form.blocks.length > maxBlocks) return { field: 'blocks', key: 'livetv.schedule.errors.blocks' };
  const channelFillers = fillerError('fillers', form.fillers);
  if (channelFillers !== null) return channelFillers;
  const starts = new Set<string>();
  for (let b = 0; b < form.blocks.length; b++) {
    const block = form.blocks[b];
    if (block === undefined) continue;
    const at = path('blocks', b);
    if (block.name.length > maxBlockName) return { field: `${at}.name`, key: 'livetv.schedule.errors.blockName' };
    if (block.days.length === 0) return { field: `${at}.days`, key: 'livetv.schedule.errors.days' };
    if (new Set(block.days).size !== block.days.length) return { field: `${at}.days`, key: 'livetv.schedule.errors.daysDistinct' };
    if (!/^\d{2}:\d{2}$/.test(block.startLocal)) return { field: `${at}.startLocal`, key: 'livetv.schedule.errors.startLocal' };
    for (const day of block.days) {
      const slot = `${day} ${block.startLocal}`;
      if (starts.has(slot)) return { field: `${at}.startLocal`, key: 'livetv.schedule.errors.startTaken' };
      starts.add(slot);
    }
    const blockFillers = fillerError(`${at}.fillers`, block.fillers);
    if (blockFillers !== null) return blockFillers;
    if (block.entries.length > maxEntriesPerBlock) return { field: `${at}.entries`, key: 'livetv.schedule.errors.entries' };
    for (let e = 0; e < block.entries.length; e++) {
      const entry = block.entries[e];
      if (entry === undefined) continue;
      const error = entryError(path(`${at}.entries`, e), entry);
      if (error !== null) return error;
    }
  }
  return null;
}
