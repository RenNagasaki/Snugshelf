import { describe, expect, it } from 'vitest';
import type { ArrTestResult } from './arrInstances';
import {
  badgeKey,
  defaultWarnings,
  fieldOfTargetCode,
  otherQualityOnInstance,
  profileOptions,
  rootOptions,
  tagOptions,
  targetBadges,
  targetDraftFrom,
  toTargetInput,
  validateTargetDraft,
  type ArrRequestTargetView,
  type TargetDraft,
} from './targets';

function target(over: Partial<ArrRequestTargetView> = {}): ArrRequestTargetView {
  return {
    id: 't-1',
    instanceId: 'arr-1',
    kind: 'radarr',
    name: 'Movies HD',
    is4K: false,
    isDefault: false,
    qualityProfileId: 4,
    rootFolderPath: '/movies',
    tags: [],
    minimumAvailability: 'released',
    seriesType: null,
    seasonFolders: null,
    animeQualityProfileId: null,
    animeRootFolderPath: null,
    animeTags: [],
    searchOnAdd: true,
    tagRequestsWithUser: false,
    version: 2,
    warnings: [],
    createdAt: '2026-12-07T00:00:00Z',
    ...over,
  };
}

const draft = (over: Partial<TargetDraft> = {}): TargetDraft => ({ ...targetDraftFrom(undefined), name: 'Movies', qualityProfileId: '4', rootFolderPath: '/movies', ...over });

describe('targetBadges', () => {
  it('no target, no badge', () => {
    expect(targetBadges([])).toEqual([]);
  });

  it('one badge per quality, standard first, "Default" when any target of the quality is the default', () => {
    const badges = targetBadges([
      { is4K: true, isDefault: false },
      { is4K: false, isDefault: false },
      { is4K: false, isDefault: true },
    ]);
    expect(badges).toEqual([
      { quality: 'standard', isDefault: true },
      { quality: '4k', isDefault: false },
    ]);
    expect(badges.map(badgeKey)).toEqual(['admin.integrations.badges.standardDefault', 'admin.integrations.badges.4k']);
  });

  it('a 4K default alone gives only the 4K (Default) badge', () => {
    expect(targetBadges([{ is4K: true, isDefault: true }]).map(badgeKey)).toEqual(['admin.integrations.badges.4kDefault']);
  });
});

describe('defaultWarnings', () => {
  it('no instance: no banner, also not for the other kind', () => {
    expect(defaultWarnings([])).toEqual([]);
  });

  it('a kind with instances but no standard default warns, even when it has a 4K default', () => {
    expect(
      defaultWarnings([
        { kind: 'radarr', targets: [] },
        { kind: 'sonarr', targets: [target({ kind: 'sonarr', is4K: true, isDefault: true }), target({ kind: 'sonarr', isDefault: false })] },
      ]),
    ).toEqual([
      { kind: 'sonarr', quality: 'standard', severity: 'warning' },
      { kind: 'radarr', quality: 'standard', severity: 'warning' },
    ]);
  });

  it('4K targets without a 4K default give only an info; the default of another instance of the kind counts', () => {
    expect(
      defaultWarnings([
        { kind: 'radarr', targets: [target({ isDefault: true })] },
        { kind: 'radarr', targets: [target({ id: 't-2', is4K: true })] },
      ]),
    ).toEqual([{ kind: 'radarr', quality: '4k', severity: 'info' }]);
  });

  it('standard and 4K defaults: no banner', () => {
    expect(defaultWarnings([{ kind: 'radarr', targets: [target({ isDefault: true }), target({ id: 't-2', is4K: true, isDefault: true })] }])).toEqual([]);
  });
});

describe('target draft validation (API codes)', () => {
  it('a complete Radarr draft is valid', () => {
    expect(validateTargetDraft(draft(), 'radarr')).toEqual([]);
  });

  it('name 1 to 200 characters after trimming', () => {
    expect(validateTargetDraft(draft({ name: '   ' }), 'radarr')).toEqual([{ field: 'name', code: 'arr.target_name_invalid' }]);
    expect(validateTargetDraft(draft({ name: 'x'.repeat(201) }), 'radarr')).toEqual([{ field: 'name', code: 'arr.target_name_invalid' }]);
    expect(validateTargetDraft(draft({ name: 'x'.repeat(200) }), 'radarr')).toEqual([]);
  });

  it('profile and root folder are required', () => {
    expect(validateTargetDraft(draft({ qualityProfileId: '', rootFolderPath: ' ' }), 'sonarr')).toEqual([
      { field: 'qualityProfileId', code: 'arr.target_profile_invalid' },
      { field: 'rootFolderPath', code: 'arr.target_root_invalid' },
    ]);
  });

  it('kind-specific values outside their lists are arr.target_field_invalid', () => {
    expect(validateTargetDraft(draft({ minimumAvailability: 'tba' as TargetDraft['minimumAvailability'] }), 'radarr')).toEqual([
      { field: 'minimumAvailability', code: 'arr.target_field_invalid' },
    ]);
    expect(validateTargetDraft(draft({ seriesType: 'weekly' as TargetDraft['seriesType'] }), 'sonarr')).toEqual([{ field: 'seriesType', code: 'arr.target_field_invalid' }]);
    expect(validateTargetDraft(draft({ seriesType: 'weekly' as TargetDraft['seriesType'] }), 'radarr')).toEqual([]);
  });

  it('server codes land at their field, the rest at the form', () => {
    expect(fieldOfTargetCode('arr.target_name_taken')).toBe('name');
    expect(fieldOfTargetCode('arr.target_profile_invalid')).toBe('qualityProfileId');
    expect(fieldOfTargetCode('arr.target_root_invalid')).toBe('rootFolderPath');
    expect(fieldOfTargetCode('arr.target_tag_invalid')).toBe('tags');
    expect(fieldOfTargetCode('arr.target_conflict')).toBeNull();
    expect(fieldOfTargetCode('item.conflict')).toBeNull();
  });
});

describe('toTargetInput', () => {
  it('Radarr: numbers for ids, Sonarr fields null, no version on create', () => {
    expect(toTargetInput(draft({ name: ' HD ', tags: [3, 7], minimumAvailability: 'inCinemas', animeTags: [9] }), 'radarr', null)).toEqual({
      name: 'HD',
      is4K: false,
      isDefault: false,
      qualityProfileId: 4,
      rootFolderPath: '/movies',
      tags: [3, 7],
      minimumAvailability: 'inCinemas',
      seriesType: null,
      seasonFolders: null,
      animeQualityProfileId: null,
      animeRootFolderPath: null,
      animeTags: null,
      searchOnAdd: true,
      tagRequestsWithUser: false,
      version: null,
    });
  });

  it('Sonarr: series fields set, empty anime choices mean "same as above", minimum availability null, version on change', () => {
    const input = toTargetInput(draft({ is4K: true, isDefault: true, seriesType: 'anime', seasonFolders: false, animeQualityProfileId: '', animeRootFolderPath: '', searchOnAdd: false }), 'sonarr', 5);
    expect(input).toMatchObject({
      is4K: true,
      isDefault: true,
      minimumAvailability: null,
      seriesType: 'anime',
      seasonFolders: false,
      animeQualityProfileId: null,
      animeRootFolderPath: null,
      animeTags: [],
      searchOnAdd: false,
      version: 5,
    });
    expect(toTargetInput(draft({ animeQualityProfileId: '8', animeRootFolderPath: '/anime' }), 'sonarr', 5)).toMatchObject({ animeQualityProfileId: 8, animeRootFolderPath: '/anime' });
  });

  it('a stored target round-trips into the same values', () => {
    const stored = target({ kind: 'sonarr', minimumAvailability: null, seriesType: 'daily', seasonFolders: false, animeQualityProfileId: 6, animeRootFolderPath: '/anime', animeTags: [2], tags: [1], tagRequestsWithUser: true });
    expect(toTargetInput(targetDraftFrom(stored), 'sonarr', stored.version)).toEqual({
      name: 'Movies HD',
      is4K: false,
      isDefault: false,
      qualityProfileId: 4,
      rootFolderPath: '/movies',
      tags: [1],
      minimumAvailability: null,
      seriesType: 'daily',
      seasonFolders: false,
      animeQualityProfileId: 6,
      animeRootFolderPath: '/anime',
      animeTags: [2],
      searchOnAdd: true,
      tagRequestsWithUser: true,
      version: 2,
    });
  });
});

describe('one instance, one quality per title (D145)', () => {
  const targets = [target({ id: 'hd' }), target({ id: 'uhd', is4K: true })];

  it('names the other quality the instance already serves', () => {
    expect(otherQualityOnInstance([target({ id: 'hd' })], { is4K: true }, null)).toBe('standard');
    expect(otherQualityOnInstance([target({ id: 'uhd', is4K: true })], { is4K: false }, null)).toBe('4k');
  });

  it('the target being edited does not count, the same quality never does', () => {
    expect(otherQualityOnInstance([target({ id: 'hd' })], { is4K: true }, 'hd')).toBeNull();
    expect(otherQualityOnInstance([target({ id: 'hd' })], { is4K: false }, null)).toBeNull();
    expect(otherQualityOnInstance(targets, { is4K: true }, 'uhd')).toBe('standard');
  });
});

describe('dropdown options from the test', () => {
  const tested: ArrTestResult = {
    success: true,
    code: null,
    message: null,
    appName: 'Radarr',
    version: '5.2.6',
    rootFolders: [{ path: '/movies', accessible: true, localPath: '/media/movies', localExists: true }],
    qualityProfiles: [
      { id: 4, name: 'HD-1080p' },
      { id: 5, name: 'Ultra-HD' },
    ],
    tags: [{ id: 3, label: 'kids' }],
    ownership: null,
  };

  it('without a test only the stored value stays, marked as not known', () => {
    expect(profileOptions(undefined, '4')).toEqual([{ value: '4', label: '4', known: false }]);
    expect(profileOptions(undefined, '')).toEqual([]);
  });

  it('a stored value the test did not report is kept and marked', () => {
    expect(profileOptions(tested, '9')).toEqual([
      { value: '4', label: 'HD-1080p', known: true },
      { value: '5', label: 'Ultra-HD', known: true },
      { value: '9', label: '9', known: false },
    ]);
    expect(rootOptions(tested, '/old')).toEqual([
      { value: '/movies', label: '/movies', known: true },
      { value: '/old', label: '/old', known: false },
    ]);
    expect(tagOptions(tested, [3, 11])).toEqual([
      { value: '3', label: 'kids', known: true },
      { value: '11', label: '11', known: false },
    ]);
  });
});
