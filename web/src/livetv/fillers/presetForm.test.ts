import { describe, expect, it } from 'vitest';
import type { FillerPresetView, FillerRole } from '../model';
import { fromView, newPresetForm, serverFieldKey, toInput, validate, withRole, type PresetForm } from './presetForm';

const valid: PresetForm = { ...newPresetForm, name: 'Bumpers', clipTag: 'bumper' };
const midRoll: PresetForm = { ...valid, role: 'midRoll', midRollMode: 'interval', intervalMinutes: '15' };

const view: FillerPresetView = {
  id: 'p1',
  ownerUserId: 'u1',
  name: 'Breaks',
  role: 'midRoll',
  condition: 'always',
  midRollMode: 'chapters',
  intervalMinutes: '20',
  minSpacingMinutes: 8,
  clipCount: '3',
  order: 'chronological',
  clipLibraryId: 'lib-1',
  clipTag: null,
  createdAt: '2026-12-01T10:00:00Z',
  updatedAt: '2026-12-01T10:00:00Z',
  version: '7',
  canEdit: true,
};

const fieldOf = (form: PresetForm) => validate(form)?.field ?? null;

describe('validate (rules of FillerPresetService.ApplyAsync)', () => {
  it('accepts a complete preset', () => {
    expect(validate(valid)).toBeNull();
    expect(validate(midRoll)).toBeNull();
  });

  it('name: 1 to 200 characters after trimming', () => {
    expect(validate({ ...valid, name: '' })).toEqual({ field: 'name', key: 'livetvFiller.invalid.name' });
    expect(fieldOf({ ...valid, name: '   ' })).toBe('name');
    expect(fieldOf({ ...valid, name: 'a' })).toBeNull();
    expect(fieldOf({ ...valid, name: 'a'.repeat(200) })).toBeNull();
    expect(fieldOf({ ...valid, name: 'a'.repeat(201) })).toBe('name');
  });

  it.each<[FillerRole, boolean]>([
    ['preRoll', true],
    ['postRoll', true],
    ['ident', true],
    ['midRoll', false],
    ['tail', false],
    ['fallback', false],
  ])('condition: role %s takes kindChange and seriesChange: %s', (role, takes) => {
    const base = role === 'midRoll' ? midRoll : { ...valid, role };
    expect(fieldOf({ ...base, condition: 'always' })).toBeNull();
    expect(fieldOf({ ...base, condition: 'kindChange' })).toBe(takes ? null : 'condition');
    expect(fieldOf({ ...base, condition: 'seriesChange' })).toBe(takes ? null : 'condition');
  });

  it('clip count: 1 to 10', () => {
    expect(fieldOf({ ...valid, clipCount: '0' })).toBe('clipCount');
    expect(fieldOf({ ...valid, clipCount: '1' })).toBeNull();
    expect(fieldOf({ ...valid, clipCount: '10' })).toBeNull();
    expect(validate({ ...valid, clipCount: '11' })).toEqual({ field: 'clipCount', key: 'livetvFiller.invalid.clipCount' });
    expect(fieldOf({ ...valid, clipCount: '' })).toBe('clipCount');
    expect(fieldOf({ ...valid, clipCount: '2.5' })).toBe('clipCount');
  });

  it('interval: 5 to 120 for midRoll only', () => {
    expect(fieldOf({ ...midRoll, intervalMinutes: '4' })).toBe('intervalMinutes');
    expect(fieldOf({ ...midRoll, intervalMinutes: '5' })).toBeNull();
    expect(fieldOf({ ...midRoll, intervalMinutes: '120' })).toBeNull();
    expect(fieldOf({ ...midRoll, intervalMinutes: '121' })).toBe('intervalMinutes');
    expect(fieldOf({ ...midRoll, intervalMinutes: '' })).toBe('intervalMinutes');
    expect(fieldOf({ ...valid, role: 'postRoll', intervalMinutes: '' })).toBeNull();
    expect(fieldOf({ ...valid, role: 'postRoll', intervalMinutes: '999' })).toBeNull();
  });

  it('spacing: 0 to 120', () => {
    expect(validate({ ...valid, minSpacingMinutes: '-1' })).toEqual({ field: 'minSpacingMinutes', key: 'livetvFiller.invalid.minSpacingMinutes' });
    expect(fieldOf({ ...valid, minSpacingMinutes: '0' })).toBeNull();
    expect(fieldOf({ ...valid, minSpacingMinutes: '120' })).toBeNull();
    expect(fieldOf({ ...valid, minSpacingMinutes: '121' })).toBe('minSpacingMinutes');
  });

  it('library or tag: at least one of both, a tag at most 100 after normalizing', () => {
    expect(validate({ ...valid, clipTag: '', clipLibraryId: '' })).toEqual({ field: 'clipLibraryId', key: 'livetvFiller.invalid.clipLibraryId' });
    expect(fieldOf({ ...valid, clipTag: '   ', clipLibraryId: '' })).toBe('clipLibraryId');
    expect(fieldOf({ ...valid, clipTag: '', clipLibraryId: 'lib-1' })).toBeNull();
    expect(fieldOf({ ...valid, clipTag: 'bumper', clipLibraryId: '' })).toBeNull();
    expect(fieldOf({ ...valid, clipTag: 'x'.repeat(100) })).toBeNull();
    expect(fieldOf({ ...valid, clipTag: `  ${'x'.repeat(100)}  ` })).toBeNull();
    expect(fieldOf({ ...valid, clipTag: 'x'.repeat(101) })).toBe('clipTag');
  });

  it('reports the first broken rule in the server order', () => {
    expect(fieldOf({ ...midRoll, name: '', condition: 'kindChange', clipCount: '0', intervalMinutes: '1' })).toBe('name');
    expect(fieldOf({ ...midRoll, condition: 'kindChange', clipCount: '0', intervalMinutes: '1' })).toBe('condition');
    expect(fieldOf({ ...midRoll, clipCount: '0', intervalMinutes: '1', minSpacingMinutes: '-1' })).toBe('clipCount');
    expect(fieldOf({ ...midRoll, intervalMinutes: '1', minSpacingMinutes: '-1' })).toBe('intervalMinutes');
    expect(fieldOf({ ...midRoll, minSpacingMinutes: '-1', clipTag: '', clipLibraryId: '' })).toBe('minSpacingMinutes');
  });
});

describe('toInput', () => {
  it('sends mid-roll mode and interval only for midRoll', () => {
    expect(toInput(midRoll)).toEqual({
      name: 'Bumpers',
      role: 'midRoll',
      condition: 'always',
      clipCount: 1,
      order: 'shuffle',
      midRollMode: 'interval',
      intervalMinutes: 15,
      minSpacingMinutes: 8,
      clipLibraryId: null,
      clipTag: 'bumper',
    });
    const postRoll = toInput({ ...midRoll, role: 'postRoll' });
    expect('midRollMode' in postRoll).toBe(false);
    expect('intervalMinutes' in postRoll).toBe(false);
  });

  it('trims the name, normalizes the tag, sends a blank tag as null and the version unchanged', () => {
    expect(toInput({ ...valid, name: '  Late  ', clipTag: '  Intro  Night ', clipLibraryId: 'lib-1' }, '41')).toMatchObject({
      name: 'Late',
      clipTag: 'intro night',
      clipLibraryId: 'lib-1',
      version: '41',
    });
    expect(toInput({ ...valid, clipTag: '  ', clipLibraryId: 'lib-1' }).clipTag).toBeNull();
    expect('version' in toInput(valid)).toBe(false);
  });
});

describe('fromView and withRole', () => {
  it('reads integer fields given as text and round-trips to the same input', () => {
    const form = fromView(view);
    expect(form).toEqual({
      name: 'Breaks',
      role: 'midRoll',
      condition: 'always',
      midRollMode: 'chapters',
      intervalMinutes: '20',
      minSpacingMinutes: '8',
      clipCount: '3',
      order: 'chronological',
      clipLibraryId: 'lib-1',
      clipTag: '',
    });
    expect(toInput(form, view.version)).toEqual({
      name: 'Breaks',
      role: 'midRoll',
      condition: 'always',
      clipCount: 3,
      order: 'chronological',
      midRollMode: 'chapters',
      intervalMinutes: 20,
      minSpacingMinutes: 8,
      clipLibraryId: 'lib-1',
      clipTag: null,
      version: '7',
    });
  });

  it('sets the condition to always for roles that take no other and keeps it otherwise', () => {
    const pre = { ...valid, condition: 'seriesChange' as const };
    expect(withRole(pre, 'tail').condition).toBe('always');
    expect(withRole(pre, 'fallback').condition).toBe('always');
    expect(withRole(pre, 'midRoll').condition).toBe('always');
    expect(withRole(pre, 'ident').condition).toBe('seriesChange');
  });
});

describe('serverFieldKey', () => {
  it('names the role in use and the inaccessible library, nothing for unknown fields', () => {
    expect(serverFieldKey('role')).toBe('livetvFiller.invalid.roleInUse');
    expect(serverFieldKey('clipLibraryId')).toBe('livetvFiller.invalid.clipLibraryAccess');
    expect(serverFieldKey('clipCount')).toBe('livetvFiller.invalid.clipCount');
    expect(serverFieldKey('version')).toBeNull();
    expect(serverFieldKey('toString')).toBeNull();
  });
});
