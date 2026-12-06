import { describe, expect, it } from 'vitest';
import { draftFrom, duplicateRows, isDirty, mappingRow, normalizeArrPath, toArrInput, type ArrInstanceView } from './arrInstances';

const stored: ArrInstanceView = {
  id: 'arr-1',
  kind: 'radarr',
  name: 'Radarr',
  baseUrl: 'http://radarr:7878',
  pathMappings: [{ from: '/movies', to: '/media/movies' }],
  removeEntryAfterDelete: false,
  hasWebhookSecret: true,
  libraryIds: [],
  createdAt: '2026-12-01T00:00:00Z',
};

describe('normalizeArrPath (like ArrPaths.TrimEnd)', () => {
  it.each([
    [' /tv/ ', '/tv'],
    ['/tv//', '/tv'],
    ['/', '/'],
    ['//', '/'],
    ['C:\\Shows\\', 'C:\\Shows'],
    ['C:\\', 'C:'],
    ['   ', ''],
  ])('%j -> %j', (input, expected) => {
    expect(normalizeArrPath(input)).toBe(expected);
  });
});

describe('duplicateRows', () => {
  it('marks every later row with the same *arr path, not the first one and not empty rows', () => {
    const rows = [mappingRow('/tv', '/a'), mappingRow('', '/x'), mappingRow('/tv/', '/b'), mappingRow('', '/y'), mappingRow('/TV', '/c'), mappingRow(' /tv', '/d')];
    expect([...duplicateRows(rows)]).toEqual([rows[2]?.key, rows[5]?.key]);
  });
});

describe('toArrInput', () => {
  it('drops rows empty on both sides but keeps a half-filled row for the server to reject', () => {
    const draft = { ...draftFrom(undefined), mappings: [mappingRow(' ', ' '), mappingRow('/tv', ''), mappingRow(' /a ', ' /b ')] };
    expect(toArrInput(draft, false).pathMappings).toEqual([
      { from: '/tv', to: '' },
      { from: '/a', to: '/b' },
    ]);
  });

  it('sends the typed key on create even when it is blank, so the server answers arr.api_key_required', () => {
    expect(toArrInput({ ...draftFrom(undefined), apiKey: '  ' }, false).apiKey).toBe('');
  });

  it('sends an empty mapping list on edit when every row was removed, never null', () => {
    expect(toArrInput({ ...draftFrom(stored), mappings: [] }, true)).toEqual({
      kind: null,
      name: 'Radarr',
      baseUrl: 'http://radarr:7878',
      apiKey: null,
      pathMappings: [],
      removeEntryAfterDelete: false,
    });
  });
});

describe('isDirty', () => {
  it('is false for the untouched draft and for an added empty row', () => {
    expect(isDirty(draftFrom(stored), stored)).toBe(false);
    const draft = draftFrom(stored);
    expect(isDirty({ ...draft, mappings: [...draft.mappings, mappingRow()] }, stored)).toBe(false);
  });

  it('is true for a typed key, a changed switch or a changed mapping', () => {
    const draft = draftFrom(stored);
    expect(isDirty({ ...draft, apiKey: 'new' }, stored)).toBe(true);
    expect(isDirty({ ...draft, removeEntryAfterDelete: true }, stored)).toBe(true);
    expect(isDirty({ ...draft, mappings: [mappingRow('/movies', '/media/films')] }, stored)).toBe(true);
  });
});
