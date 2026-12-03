import { describe, expect, it } from 'vitest';
import type { ChannelView } from '../model';
import { clearableFields, fromView, hasChanges, newChannelForm, toCreate, toPatch, validateChannel, type ChannelForm } from './channelForm';

const view = (over: Partial<ChannelView> = {}): ChannelView => ({
  id: 'c1',
  number: '7',
  name: 'Movies',
  description: 'Old films',
  ownerUserId: 'u1',
  visibility: 'selected',
  memberIds: ['u2', 'u3'],
  playback: 'default',
  timeZone: 'Etc/UTC',
  roundStartMinutes: '15',
  profileKey: 'hd',
  lowProfileKey: 'sd',
  audioLanguage: 'ger',
  subtitleRule: 'language',
  subtitleLanguage: 'eng',
  logoUrl: null,
  logoPosition: 'topRight',
  logoMode: 'always',
  ageRating: 12,
  hasUnrated: false,
  ratingStale: false,
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  version: '41',
  canEdit: true,
  ...over,
});

const profiles = { profiles: [{ key: 'hd', width: 1920, height: 1080, fps: 25, videoBitrate: 6_000_000 }, { key: 'sd', width: 1280, height: 720, fps: 25, videoBitrate: 3_000_000 }] };

describe('toCreate', () => {
  it('sends only the required fields and the preselected first profile for an untouched form', () => {
    expect(toCreate({ ...newChannelForm(profiles, 'u1'), name: '  News  ' })).toEqual({
      name: 'News',
      visibility: 'private',
      playback: 'default',
      profileKey: 'hd',
      subtitleRule: 'off',
      logoPosition: 'topLeft',
      logoMode: 'always',
    });
  });

  it('sends every filled field with numbers as numbers', () => {
    const form: ChannelForm = {
      ...newChannelForm(profiles, 'u1'),
      name: 'News',
      number: '7001',
      description: ' Daily ',
      visibility: 'selected',
      memberIds: ['u2'],
      playback: 'liveHls',
      timeZone: 'Europe/Berlin',
      roundStartMinutes: '30',
      profileKey: 'sd',
      lowProfileKey: 'sd',
      audioLanguage: 'ger',
      subtitleRule: 'language',
      subtitleLanguage: 'eng',
      logoPosition: 'bottomLeft',
      logoMode: 'intermittent',
    };
    expect(toCreate(form)).toEqual({
      name: 'News',
      number: 7001,
      description: 'Daily',
      visibility: 'selected',
      memberIds: ['u2'],
      playback: 'liveHls',
      timeZone: 'Europe/Berlin',
      roundStartMinutes: 30,
      profileKey: 'sd',
      lowProfileKey: 'sd',
      audioLanguage: 'ger',
      subtitleRule: 'language',
      subtitleLanguage: 'eng',
      logoPosition: 'bottomLeft',
      logoMode: 'intermittent',
    });
  });

  it('sends no members unless the visibility is selected', () => {
    expect(toCreate({ ...newChannelForm(profiles, 'u1'), name: 'A', visibility: 'allUsers', memberIds: ['u2'] })).not.toHaveProperty('memberIds');
  });
});

describe('toPatch', () => {
  const directory = new Set(['u2', 'u3', 'u4']);

  it('sends only the version for an unchanged form', () => {
    const patch = toPatch(view(), fromView(view()), directory);
    expect(patch).toEqual({ version: '41' });
    expect(hasChanges(patch)).toBe(false);
  });

  it('sends the baseline version and only the changed field', () => {
    expect(toPatch(view(), { ...fromView(view()), name: 'Films' }, directory)).toEqual({ version: '41', name: 'Films' });
  });

  it.each(clearableFields)('puts an emptied %s into clear and never sets it', (field) => {
    const patch = toPatch(view(), { ...fromView(view()), [field]: '' }, directory);
    expect(patch).toEqual({ version: '41', clear: [field] });
  });

  it('sets a changed clearable field without clearing it', () => {
    expect(toPatch(view(), { ...fromView(view()), roundStartMinutes: '30', audioLanguage: 'fre' }, directory)).toEqual({
      version: '41',
      roundStartMinutes: 30,
      audioLanguage: 'fre',
    });
  });

  it('does not clear a field that was already empty', () => {
    expect(toPatch(view({ description: null }), { ...fromView(view({ description: null })), description: '  ' }, directory)).toEqual({ version: '41' });
  });

  it('never clears time zone or number, and sends a changed time zone', () => {
    expect(toPatch(view(), { ...fromView(view()), timeZone: '', number: '' }, directory)).toEqual({ version: '41' });
    expect(toPatch(view(), { ...fromView(view()), timeZone: 'Europe/Berlin', number: '8' }, directory)).toEqual({
      version: '41',
      timeZone: 'Europe/Berlin',
      number: 8,
    });
  });

  it('sends a changed member set reduced to the directory, and none while the directory is unknown', () => {
    const stored = view({ memberIds: ['u2', 'gone'] });
    const form = { ...fromView(stored), memberIds: ['u2', 'gone', 'u4'] };
    expect(toPatch(stored, form, directory)).toEqual({ version: '41', memberIds: ['u2', 'u4'] });
    expect(toPatch(stored, form, null)).toEqual({ version: '41' });
    expect(toPatch(stored, fromView(stored), directory)).toEqual({ version: '41' });
  });

  it('sends the owner only when it changed', () => {
    expect(toPatch(view(), { ...fromView(view()), ownerUserId: 'u4' }, directory)).toEqual({ version: '41', ownerUserId: 'u4' });
  });
});

describe('validateChannel', () => {
  const form = (over: Partial<ChannelForm>) => ({ ...fromView(view()), ...over });

  it.each([
    ['', 'name'],
    ['a', null],
    ['a'.repeat(200), null],
    ['a'.repeat(201), 'name'],
  ])('name of length %#', (name, field) => {
    expect(validateChannel(form({ name }), 'edit')?.field ?? null).toBe(field);
  });

  it('requires a number of at least 1 on edit and allows an empty one on create', () => {
    expect(validateChannel(form({ number: '' }), 'edit')).toEqual({ field: 'number', key: 'livetv.channel.errors.number' });
    expect(validateChannel(form({ number: '0' }), 'create')?.field).toBe('number');
    expect(validateChannel(form({ number: '' }), 'create')).toBeNull();
  });

  it('requires a subtitle language for the rule language only', () => {
    expect(validateChannel(form({ subtitleRule: 'language', subtitleLanguage: '' }), 'edit')).toEqual({
      field: 'subtitleLanguage',
      key: 'livetv.channel.errors.subtitleLanguage',
    });
    expect(validateChannel(form({ subtitleRule: 'forced', subtitleLanguage: '' }), 'edit')).toBeNull();
  });

  it('limits the description to 2000 characters', () => {
    expect(validateChannel(form({ description: 'a'.repeat(2000) }), 'edit')).toBeNull();
    expect(validateChannel(form({ description: 'a'.repeat(2001) }), 'edit')?.field).toBe('description');
  });
});
