import { describe, expect, it } from 'vitest';
import type { ScheduleEntryView, ScheduleView } from '../model';
import {
  fromView,
  move,
  newBlock,
  newEntry,
  toView,
  validate,
  withKind,
  withOrder,
  withPlayMode,
  withSource,
  type BlockForm,
  type EntryForm,
  type ScheduleForm,
} from './scheduleForm';

const entryView = (over: Partial<ScheduleEntryView> = {}): ScheduleEntryView => ({
  id: 'e1',
  sourceKind: 'season',
  sourceItemId: 'season-1',
  sourcePlaylistId: null,
  order: 'random',
  playMode: 'count',
  count: 3,
  durationMinutes: null,
  fixedStartLocal: '20:15:00',
  minRepeatDistance: 4,
  customTitle: 'Late show',
  keepMultiPartTogether: true,
  sourceTitle: 'Show: Season 1',
  sourceForbidden: false,
  ...over,
});

const stored: ScheduleView = {
  version: '9',
  fillers: [{ role: 'postRoll', fillerPresetId: 'p1' }],
  blocks: [
    {
      id: 'b1',
      name: 'Evening',
      days: ['monday', 'friday'],
      startLocal: '18:00:00',
      entries: [
        entryView(),
        entryView({ id: 'e2', sourceKind: 'playlist', sourceItemId: null, sourcePlaylistId: 'pl1', order: 'chronological', playMode: 'duration', count: null, durationMinutes: 90, fixedStartLocal: null, minRepeatDistance: null, customTitle: null, keepMultiPartTogether: false, sourceTitle: 'Mine' }),
      ],
      fillers: [{ role: 'ident', fillerPresetId: 'p2' }],
    },
    { id: 'b2', name: null, days: ['sunday'], startLocal: '06:30:00', entries: [], fillers: [] },
  ],
};

/** A valid form with one block and one entry, changed by `block` and `entry`. */
function formWith(entry: Partial<EntryForm> = {}, block: Partial<BlockForm> = {}, more: Partial<ScheduleForm> = {}): ScheduleForm {
  const base: EntryForm = { ...newEntry(), sourceItemId: 'movie-1', sourceTitle: 'Movie' };
  return { version: 1, fillers: [], blocks: [{ ...newBlock(), entries: [{ ...base, ...entry }], ...block }], ...more };
}

const fieldOf = (form: ScheduleForm) => validate(form)?.field ?? null;

describe('fromView and toView', () => {
  it('round trips a stored schedule unchanged', () => {
    expect(toView(fromView(stored))).toEqual(stored);
  });

  it('sends new blocks and entries with null ids and times as HH:mm:00', () => {
    const form = formWith({ fixedStartLocal: '07:05' }, { startLocal: '06:00', name: '  ' });
    const body = toView(form);
    expect(body.blocks[0]).toMatchObject({ id: null, name: null, startLocal: '06:00:00' });
    expect(body.blocks[0]?.entries[0]).toEqual({
      id: null,
      sourceKind: 'movie',
      sourceItemId: 'movie-1',
      sourcePlaylistId: null,
      order: 'chronological',
      playMode: 'one',
      count: null,
      durationMinutes: null,
      fixedStartLocal: '07:05:00',
      minRepeatDistance: null,
      customTitle: null,
      keepMultiPartTogether: false,
      sourceTitle: 'Movie',
      sourceForbidden: false,
    });
  });
});

describe('validate', () => {
  it('accepts a valid form', () => {
    expect(validate(formWith())).toBeNull();
  });

  it.each([
    ['0', 'blocks[0].entries[0].count'],
    ['1', null],
    ['100', null],
    ['101', 'blocks[0].entries[0].count'],
    ['', 'blocks[0].entries[0].count'],
  ])('count %s in count mode', (count, field) => {
    expect(fieldOf(formWith({ playMode: 'count', count }))).toBe(field);
  });

  it.each([
    ['4', 'blocks[0].entries[0].durationMinutes'],
    ['5', null],
    ['1440', null],
    ['1441', 'blocks[0].entries[0].durationMinutes'],
  ])('duration %s in duration mode', (durationMinutes, field) => {
    expect(fieldOf(formWith({ playMode: 'duration', durationMinutes }))).toBe(field);
  });

  it.each([
    ['0', 'blocks[0].entries[0].minRepeatDistance'],
    ['1', null],
    ['1000', null],
    ['1001', 'blocks[0].entries[0].minRepeatDistance'],
  ])('minRepeatDistance %s with order random', (minRepeatDistance, field) => {
    expect(fieldOf(formWith({ order: 'random', minRepeatDistance }))).toBe(field);
  });

  it('refuses count, duration and repeat distance outside their mode and order', () => {
    expect(validate(formWith({ playMode: 'one', count: '2' }))).toEqual({ field: 'blocks[0].entries[0].count', key: 'livetv.schedule.errors.countMode' });
    expect(fieldOf(formWith({ playMode: 'count', count: '2', durationMinutes: '30' }))).toBe('blocks[0].entries[0].durationMinutes');
    expect(validate(formWith({ order: 'shuffle', minRepeatDistance: '3' }))).toEqual({
      field: 'blocks[0].entries[0].minRepeatDistance',
      key: 'livetv.schedule.errors.repeatOrder',
    });
  });

  it.each([
    [200, null],
    [201, 'blocks[0].name'],
  ])('block name of %i characters', (length, field) => {
    expect(fieldOf(formWith({}, { name: 'a'.repeat(length) }))).toBe(field);
  });

  it.each([
    [200, null],
    [201, 'blocks[0].entries[0].customTitle'],
  ])('custom title of %i characters', (length, field) => {
    expect(fieldOf(formWith({ customTitle: 'a'.repeat(length) }))).toBe(field);
  });

  it('needs at least one day and each day once', () => {
    expect(validate(formWith({}, { days: [] }))).toEqual({ field: 'blocks[0].days', key: 'livetv.schedule.errors.days' });
    expect(validate(formWith({}, { days: ['monday', 'monday'] }))).toEqual({ field: 'blocks[0].days', key: 'livetv.schedule.errors.daysDistinct' });
  });

  it('refuses two blocks starting at the same time on one day at the second block', () => {
    const form = formWith({}, { days: ['monday', 'tuesday'], startLocal: '20:00' });
    const second: BlockForm = { ...newBlock(), days: ['tuesday'], startLocal: '20:00' };
    expect(validate({ ...form, blocks: [...form.blocks, second] })).toEqual({ field: 'blocks[1].startLocal', key: 'livetv.schedule.errors.startTaken' });
    expect(validate({ ...form, blocks: [...form.blocks, { ...second, days: ['wednesday'] }] })).toBeNull();
  });

  it('reports a missing source at the id of its kind', () => {
    expect(fieldOf(formWith({ sourceItemId: null }))).toBe('blocks[0].entries[0].sourceItemId');
    expect(fieldOf(formWith({ sourceKind: 'playlist', sourceItemId: null, sourcePlaylistId: null }))).toBe('blocks[0].entries[0].sourcePlaylistId');
    expect(fieldOf(formWith({ sourceKind: 'playlist', sourceItemId: null, sourcePlaylistId: 'pl' }))).toBeNull();
  });

  it('refuses a second filler of a role in one scope, channel-wide and per block', () => {
    const first = { role: 'preRoll' as const, fillerPresetId: 'a' };
    const twice = [first, { role: 'preRoll' as const, fillerPresetId: 'b' }];
    expect(validate(formWith({}, {}, { fillers: twice }))).toEqual({ field: 'fillers[1].role', key: 'livetv.schedule.errors.fillerRole' });
    expect(fieldOf(formWith({}, { fillers: twice }))).toBe('blocks[0].fillers[1].role');
    expect(fieldOf(formWith({}, { fillers: [first, { role: 'postRoll', fillerPresetId: 'b' }] }))).toBeNull();
  });

  it('reports the first error in document order', () => {
    const form = formWith({ count: '5' }, { name: 'a'.repeat(201) });
    expect(fieldOf(form)).toBe('blocks[0].name');
  });

  it('limits blocks to 100 and entries per block to 100', () => {
    const blocks = Array.from({ length: 101 }, (_, i) => ({ ...newBlock(), startLocal: `${String(i % 24).padStart(2, '0')}:${String(i).padStart(2, '0').slice(-2)}` }));
    expect(fieldOf({ version: 1, fillers: [], blocks })).toBe('blocks');
    const entries = Array.from({ length: 101 }, () => ({ ...newEntry(), sourceItemId: 'm' }));
    expect(fieldOf(formWith({}, { entries }))).toBe('blocks[0].entries');
    expect(fieldOf(formWith({}, { entries: entries.slice(1) }))).toBeNull();
  });
});

describe('auto-clear', () => {
  const full: EntryForm = {
    ...newEntry(),
    sourceKind: 'show',
    sourceItemId: 'show-1',
    sourceTitle: 'Show',
    order: 'random',
    playMode: 'count',
    count: '3',
    durationMinutes: '',
    minRepeatDistance: '5',
    keepMultiPartTogether: true,
  };

  it('a kind change drops the source and keepMultiPartTogether outside season and show', () => {
    expect(withKind(full, 'movie')).toMatchObject({ sourceKind: 'movie', sourceItemId: null, sourcePlaylistId: null, sourceTitle: null, keepMultiPartTogether: false });
    expect(withKind(full, 'season')).toMatchObject({ sourceItemId: null, keepMultiPartTogether: true });
    expect(withKind(full, 'show')).toBe(full);
  });

  it('a play mode change clears count and duration that no longer apply', () => {
    expect(withPlayMode(full, 'duration')).toMatchObject({ count: '', durationMinutes: '' });
    expect(withPlayMode({ ...full, playMode: 'duration', count: '', durationMinutes: '60' }, 'flood')).toMatchObject({ count: '', durationMinutes: '' });
    expect(withPlayMode(full, 'count').count).toBe('3');
  });

  it('an order change clears the repeat distance outside random', () => {
    expect(withOrder(full, 'shuffle').minRepeatDistance).toBe('');
    expect(withOrder(full, 'random').minRepeatDistance).toBe('5');
  });

  it('a chosen source goes to the id of the kind and drops the other one', () => {
    expect(withSource({ ...full, sourceKind: 'playlist', sourceItemId: 'stale' }, 'pl1', 'Mine')).toMatchObject({ sourcePlaylistId: 'pl1', sourceItemId: null, sourceTitle: 'Mine' });
    expect(withSource(full, 'show-2', 'Other')).toMatchObject({ sourceItemId: 'show-2', sourcePlaylistId: null });
  });

  it('move keeps the list within its bounds', () => {
    expect(move(['a', 'b', 'c'], 0, 1)).toEqual(['b', 'a', 'c']);
    expect(move(['a', 'b', 'c'], 0, -1)).toEqual(['a', 'b', 'c']);
    expect(move(['a', 'b', 'c'], 2, 1)).toEqual(['a', 'b', 'c']);
  });
});
