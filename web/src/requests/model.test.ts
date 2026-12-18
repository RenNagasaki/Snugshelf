import { describe, expect, it } from 'vitest';
import type { UserView } from '../api/client';
import { ApiError } from '../api/problem';
import {
  advancedOverrides,
  allChecked,
  allSeasons,
  availabilityBadges,
  cardOffer,
  displayStatus,
  initialQuality,
  itemOffer,
  menuChoices,
  outcomeKey,
  outcomeOfCreated,
  outcomeOfError,
  outcomeOfLocal,
  quickDraft,
  isUhdVersion,
  progressPercent,
  qualityChoices,
  queueActions,
  requestAdvanced,
  seasonChoices,
  seasonList,
  toDecision,
  toggleSeason,
  toRequestCreate,
  userRequestRights,
  validateRequestDraft,
  type DiscoverSeasonView,
  type DiscoverTitleView,
  type QualityState,
  type RequestDraft,
  type RequestRightsView,
  type TargetDefaults,
} from './model';

const none = { state: 'none' as const };

function rights(over: Partial<RequestRightsView> = {}): RequestRightsView {
  return {
    canRequest: true,
    canRequest4K: true,
    canRequestAdvanced: false,
    autoApprove: false,
    autoApprove4K: false,
    movieQuotaRemaining: null,
    showQuotaRemaining: null,
    hasDefaultTarget: true,
    hasDefault4KTarget: true,
    ...over,
  };
}

function season(number: number, standard: QualityState, uhd: QualityState = 'none'): DiscoverSeasonView {
  return { number, name: null, episodeCount: 10, airDate: null, standard, uhd };
}

function view(over: Partial<DiscoverTitleView> = {}): DiscoverTitleView {
  return {
    kind: 'movie',
    catalogueId: 'tmdb:603',
    title: 'The Matrix',
    year: 1999,
    overview: null,
    posterUrl: null,
    itemId: null,
    watchlist: false,
    availability: { standard: none, uhd: none },
    seasons: [],
    rights: rights(),
    ...over,
  };
}

const show = (seasons: DiscoverSeasonView[], over: Partial<DiscoverTitleView> = {}) => view({ kind: 'show', catalogueId: 'tmdb:1399', seasons, ...over });

describe('availability badges', () => {
  it('lists the states other than none per quality, standard first, with the download progress in percent', () => {
    expect(availabilityBadges({ standard: { state: 'available' }, uhd: { state: 'downloading', progress: 0.42 } })).toEqual([
      { quality: 'standard', state: 'available', percent: null },
      { quality: 'uhd', state: 'downloading', percent: 42 },
    ]);
    expect(availabilityBadges({ standard: { state: 'partial' }, uhd: { state: 'requested' } })).toEqual([
      { quality: 'standard', state: 'partial', percent: null },
      { quality: 'uhd', state: 'requested', percent: null },
    ]);
  });

  it('gives nothing without availability or with none in both qualities, and no percent without a progress', () => {
    expect(availabilityBadges(undefined)).toEqual([]);
    expect(availabilityBadges(null)).toEqual([]);
    expect(availabilityBadges({ standard: none, uhd: none })).toEqual([]);
    expect(availabilityBadges({ standard: { state: 'downloading', progress: null }, uhd: none })).toEqual([
      { quality: 'standard', state: 'downloading', percent: null },
    ]);
  });
});

describe('4K like VideoQuality.Is4K', () => {
  it('counts 3840x1600, 4096x1716 and 3200x1340 as 4K, 2560x1440, 1920x1080 and no dimensions as standard', () => {
    expect([isUhdVersion(3840, 1600), isUhdVersion(4096, 1716), isUhdVersion(3200, 1340), isUhdVersion(null, 2160)]).toEqual([true, true, true, true]);
    expect([isUhdVersion(2560, 1440), isUhdVersion(1920, 1080), isUhdVersion(null, null), isUhdVersion(3199, 1999)]).toEqual([false, false, false, false]);
  });
});

describe('rights of a user', () => {
  const user = (over: Partial<UserView>): UserView => ({
    id: 'u', name: 'u', role: 'user', isGuest: false, disabled: false, disabledAt: null, createdAt: '2026-12-01T00:00:00Z', lastLoginAt: null,
    lastActivityAt: null, maxAge: null, unratedPolicy: 'show', canCreateChannels: false, canRequest: true, canRequest4K: false,
    canRequestAdvanced: false, autoApprove: false, autoApprove4K: false, ...over,
  });

  it('admins have both rights, guests and disabled users none, users their own', () => {
    expect(userRequestRights(user({ role: 'admin', canRequest: false }))).toEqual({ canRequest: true, canRequest4K: true });
    expect(userRequestRights(user({ isGuest: true }))).toEqual({ canRequest: false, canRequest4K: false });
    expect(userRequestRights(user({ disabled: true }))).toEqual({ canRequest: false, canRequest4K: false });
    expect(userRequestRights(user({ canRequest4K: true, canRequest: false }))).toEqual({ canRequest: false, canRequest4K: true });
    expect(userRequestRights(undefined)).toEqual({ canRequest: false, canRequest4K: false });
  });

  it('offers a quality on a card only with its right while it is not available or requested', () => {
    const standardOnly = { canRequest: true, canRequest4K: false };
    expect(cardOffer(standardOnly, undefined)).toEqual(['standard']);
    expect(cardOffer(standardOnly, { standard: { state: 'partial' }, uhd: none })).toEqual(['standard']);
    expect(cardOffer(standardOnly, { standard: { state: 'available' }, uhd: none })).toEqual([]);
    expect(cardOffer(standardOnly, { standard: { state: 'requested' }, uhd: none })).toEqual([]);
    expect(cardOffer({ canRequest: true, canRequest4K: true }, { standard: { state: 'available' }, uhd: none })).toEqual(['uhd']);
    expect(cardOffer({ canRequest: false, canRequest4K: false }, undefined)).toEqual([]);
  });

  it('offers a movie on its item page in each quality it lacks locally, a show in both', () => {
    const both = { canRequest: true, canRequest4K: true };
    const hd = [{ width: 1920, height: 1080 }];
    const uhd = [{ width: 3840, height: 1600 }];
    expect(itemOffer(both, 'movie', hd)).toEqual(['uhd']);
    expect(itemOffer(both, 'movie', uhd)).toEqual(['standard']);
    expect(itemOffer(both, 'movie', [...hd, ...uhd])).toEqual([]);
    expect(itemOffer({ canRequest: false, canRequest4K: true }, 'movie', uhd)).toEqual([]);
    expect(itemOffer(both, 'show', [])).toEqual(['standard', 'uhd']);
    expect(itemOffer({ canRequest: true, canRequest4K: false }, 'show', [])).toEqual(['standard']);
  });
});

describe('quality choice', () => {
  it('shows 4K only with the right and a 4K default request target', () => {
    expect(qualityChoices(view({ rights: rights({ hasDefault4KTarget: false }) })).map((c) => c.quality)).toEqual(['standard']);
    expect(qualityChoices(view({ rights: rights({ canRequest4K: false }) })).map((c) => c.quality)).toEqual(['standard']);
    expect(qualityChoices(view({ rights: rights({ canRequest: false }) })).map((c) => c.quality)).toEqual(['uhd']);
    expect(qualityChoices(view({ rights: rights({ canRequest: false, canRequest4K: false }) }))).toEqual([]);
  });

  it('blocks standard without a default request target and a quality the movie already has', () => {
    expect(qualityChoices(view({ rights: rights({ hasDefaultTarget: false }) }))).toEqual([
      { quality: 'standard', blocked: 'noTarget' },
      { quality: 'uhd', blocked: null },
    ]);
    expect(qualityChoices(view({ availability: { standard: { state: 'available' }, uhd: { state: 'requested' } } }))).toEqual([
      { quality: 'standard', blocked: 'available' },
      { quality: 'uhd', blocked: 'requested' },
    ]);
    expect(qualityChoices(view({ availability: { standard: { state: 'downloading', progress: 0.1 }, uhd: { state: 'partial' } } }))).toEqual([
      { quality: 'standard', blocked: 'requested' },
      { quality: 'uhd', blocked: null },
    ]);
  });

  it('blocks a quality of a show when every season is present or requested in it', () => {
    expect(qualityChoices(show([season(1, 'available', 'none'), season(2, 'requested', 'partial')]))).toEqual([
      { quality: 'standard', blocked: 'requested' },
      { quality: 'uhd', blocked: null },
    ]);
    expect(qualityChoices(show([season(1, 'available', 'available'), season(2, 'available', 'available')]))).toEqual([
      { quality: 'standard', blocked: 'available' },
      { quality: 'uhd', blocked: 'available' },
    ]);
  });

  it('starts with the preferred quality when it is open, else the first open one, else none', () => {
    const open = [{ quality: 'standard' as const, blocked: null }, { quality: 'uhd' as const, blocked: null }];
    expect(initialQuality(open, 'uhd')).toBe('uhd');
    expect(initialQuality(open, undefined)).toBe('standard');
    expect(initialQuality([{ quality: 'standard', blocked: 'available' }, { quality: 'uhd', blocked: null }], 'standard')).toBe('uhd');
    expect(initialQuality([{ quality: 'standard', blocked: 'noTarget' }], undefined)).toBeNull();
  });
});

describe('season selection', () => {
  const seasons = [season(2, 'requested'), season(0, 'none'), season(1, 'available'), season(3, 'partial'), season(4, 'downloading'), season(5, 'none')];

  it('sorts, disables present, requested and downloading seasons and keeps partial ones open', () => {
    expect(seasonChoices(seasons, 'standard').map((c) => [c.number, c.blocked])).toEqual([
      [0, null],
      [1, 'available'],
      [2, 'requested'],
      [3, null],
      [4, 'requested'],
      [5, null],
    ]);
    expect(seasonChoices(seasons, 'uhd').every((c) => c.blocked === null)).toBe(true);
  });

  it('"all" takes every open season above 0, specials only by hand', () => {
    const choices = seasonChoices(seasons, 'standard');
    expect(allSeasons(choices)).toEqual([3, 5]);
    expect(allChecked([3, 5], choices)).toBe(true);
    expect(allChecked([0, 3], choices)).toBe(false);
    expect(allChecked([], seasonChoices([season(1, 'available')], 'standard'))).toBe(false);
  });

  it('toggles open seasons sorted and never adds a blocked one', () => {
    const choices = seasonChoices(seasons, 'standard');
    expect(toggleSeason([5], choices, 0, true)).toEqual([0, 5]);
    expect(toggleSeason([0, 5], choices, 5, false)).toEqual([0]);
    expect(toggleSeason([5], choices, 1, true)).toEqual([5]);
    expect(toggleSeason([2, 5], choices, 3, true)).toEqual([3, 5]);
  });
});

describe('dialog validation with the API codes', () => {
  const draft = (over: Partial<RequestDraft>): RequestDraft => ({ kind: 'movie', catalogueId: 'tmdb:603', quality: 'standard', seasons: [], advanced: null, ...over });

  it('accepts a movie in an open quality', () => {
    expect(validateRequestDraft(draft({}), view())).toEqual([]);
    expect(validateRequestDraft(draft({ quality: 'uhd' }), view())).toEqual([]);
  });

  it('reports forbidden without the right and no_target for 4K without a 4K default', () => {
    expect(validateRequestDraft(draft({}), view({ rights: rights({ canRequest: false }) }))).toEqual(['media_request.forbidden']);
    expect(validateRequestDraft(draft({ quality: 'uhd' }), view({ rights: rights({ hasDefault4KTarget: false }) }))).toEqual(['media_request.no_target']);
    expect(validateRequestDraft(draft({ quality: 'uhd' }), view({ rights: rights({ canRequest4K: false }) }))).toEqual(['media_request.forbidden']);
    expect(validateRequestDraft(draft({}), view({ rights: rights({ hasDefaultTarget: false }) }))).toEqual(['media_request.no_target']);
  });

  it('lets an advanced user pick a request target when the quality has no default', () => {
    const advanced = { targetId: 't2', qualityProfileId: '4', rootFolderPath: '/m', tags: [] };
    expect(validateRequestDraft(draft({ advanced }), view({ rights: rights({ hasDefaultTarget: false, canRequestAdvanced: true }) }))).toEqual([]);
    expect(validateRequestDraft(draft({ advanced }), view())).toEqual(['media_request.advanced_forbidden']);
  });

  it('reports already_available for a movie present in the quality and duplicate for a requested one', () => {
    expect(validateRequestDraft(draft({}), view({ availability: { standard: { state: 'available' }, uhd: none } }))).toEqual(['media_request.already_available']);
    expect(validateRequestDraft(draft({}), view({ availability: { standard: { state: 'requested' }, uhd: none } }))).toEqual(['media_request.duplicate']);
  });

  it('needs at least one open season of a show', () => {
    const s = [season(1, 'available'), season(2, 'none')];
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [2] }), show(s))).toEqual([]);
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [] }), show(s))).toEqual(['media_request.season_invalid']);
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [1, 2] }), show(s))).toEqual(['media_request.season_invalid']);
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [9] }), show(s))).toEqual(['media_request.season_invalid']);
  });

  it('counts movies as one and shows by seasons against the remaining quota, at the boundary', () => {
    expect(validateRequestDraft(draft({}), view({ rights: rights({ movieQuotaRemaining: 1 }) }))).toEqual([]);
    expect(validateRequestDraft(draft({}), view({ rights: rights({ movieQuotaRemaining: 0 }) }))).toEqual(['media_request.quota_exceeded']);
    const s = [season(1, 'none'), season(2, 'none')];
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [1, 2] }), show(s, { rights: rights({ showQuotaRemaining: 2 }) }))).toEqual([]);
    expect(validateRequestDraft(draft({ kind: 'show', seasons: [1, 2] }), show(s, { rights: rights({ showQuotaRemaining: 1 }) }))).toEqual([
      'media_request.quota_exceeded',
    ]);
  });
});

describe('request body', () => {
  const target: TargetDefaults = { targetId: 't1', isDefault: true, qualityProfileId: 4, rootFolderPath: '/movies', tags: [3, 1] };

  it('sends kind, id and quality; seasons only for shows; no overrides for an untouched draft', () => {
    expect(toRequestCreate({ kind: 'movie', catalogueId: 'tmdb:603', quality: 'uhd', seasons: [], advanced: null }, undefined)).toEqual({ kind: 'movie', catalogueId: 'tmdb:603', is4K: true });
    expect(toRequestCreate({ kind: 'show', catalogueId: 'tmdb:1399', quality: 'standard', seasons: [1, 3], advanced: null }, undefined)).toEqual({
      kind: 'show',
      catalogueId: 'tmdb:1399',
      is4K: false,
      seasons: [1, 3],
    });
  });

  it('sends only the advanced values that differ from the request target, tags in any order are equal', () => {
    expect(advancedOverrides({ targetId: 't1', qualityProfileId: '4', rootFolderPath: '/movies', tags: [1, 3] }, target)).toEqual({});
    expect(advancedOverrides({ targetId: 't1', qualityProfileId: '7', rootFolderPath: '/other', tags: [] }, target)).toEqual({
      qualityProfileId: 7,
      rootFolderPath: '/other',
      tags: [],
    });
    expect(advancedOverrides({ targetId: 't9', qualityProfileId: '2', rootFolderPath: '/x', tags: [5] }, { ...target, targetId: 't9', isDefault: false, qualityProfileId: 2, rootFolderPath: '/x', tags: [5] })).toEqual({
      targetId: 't9',
    });
    expect(advancedOverrides(null, target)).toEqual({});
    expect(advancedOverrides({ targetId: 't1', qualityProfileId: '7', rootFolderPath: '', tags: [] }, undefined)).toEqual({});
  });
});

describe('queue actions per status', () => {
  const admin = { isAdmin: true, isOwner: false };
  const owner = { isAdmin: false, isOwner: true };
  const stranger = { isAdmin: false, isOwner: false };

  it('admins approve and decline pending and failed, retry failed and cancel every status', () => {
    expect(queueActions('pending', admin)).toEqual(['approve', 'decline', 'cancel']);
    expect(queueActions('failed', admin)).toEqual(['approve', 'decline', 'retry', 'cancel']);
    expect(queueActions('sent', admin)).toEqual(['cancel']);
    expect(queueActions('available', admin)).toEqual(['cancel']);
  });

  it('the owner cancels only pending and failed; nobody else acts', () => {
    expect(queueActions('pending', owner)).toEqual(['cancel']);
    expect(queueActions('failed', owner)).toEqual(['cancel']);
    expect(queueActions('sent', owner)).toEqual([]);
    expect(queueActions('declined', owner)).toEqual([]);
    expect(queueActions('pending', stranger)).toEqual([]);
  });
});

describe('shown status', () => {
  it('a sent request with a progress is downloading, with its percent', () => {
    expect(displayStatus({ status: 'sent', progress: 0.42 })).toBe('downloading');
    expect(progressPercent({ status: 'sent', progress: 0.425 })).toBe(43);
    expect(displayStatus({ status: 'sent', progress: null })).toBe('sent');
    expect(progressPercent({ status: 'sent', progress: null })).toBeNull();
    expect(displayStatus({ status: 'available', progress: 1 })).toBe('available');
    expect(progressPercent({ status: 'available', progress: 1 })).toBeNull();
  });

  it('lists seasons sorted, movies have none', () => {
    expect(seasonList([3, 1, 10])).toBe('1, 3, 10');
    expect(seasonList(null)).toBeNull();
  });
});

describe('approval', () => {
  const targets: TargetDefaults[] = [
    { targetId: 'def', isDefault: true, qualityProfileId: 4, rootFolderPath: '/movies', tags: [] },
    { targetId: 'own', isDefault: false, qualityProfileId: 6, rootFolderPath: '/kids', tags: [2] },
  ];

  it('shows the request target of the request with its overrides, the default when it is gone', () => {
    expect(requestAdvanced({ targetId: 'own', qualityProfileId: 9, rootFolderPath: null, tags: null }, targets)).toEqual({
      targetId: 'own',
      qualityProfileId: '9',
      rootFolderPath: '/kids',
      tags: [2],
    });
    expect(requestAdvanced({ targetId: 'gone', qualityProfileId: 9, rootFolderPath: '/x', tags: [7] }, targets)).toEqual({
      targetId: 'def',
      qualityProfileId: '4',
      rootFolderPath: '/movies',
      tags: [],
    });
  });

  it('sends the version and only changed seasons and values', () => {
    expect(toDecision({ version: 3, seasons: [1, 2] }, null, undefined, [1, 2])).toEqual({ version: 3 });
    expect(toDecision({ version: 3, seasons: [2, 1] }, null, undefined, [2])).toEqual({ version: 3, seasons: [2] });
    expect(toDecision({ version: 3, seasons: null }, { targetId: 'def', qualityProfileId: '5', rootFolderPath: '/movies', tags: [] }, targets[0], null)).toEqual({
      version: 3,
      qualityProfileId: 5,
    });
  });
});

describe('quick request', () => {
  const apiError = (code: string, status = 409) => new ApiError({ status, code });

  it('maps a created request to its state', () => {
    expect(outcomeOfCreated({ status: 'pending', failureCode: null }, 'standard')).toEqual({ quality: 'standard', state: 'pending' });
    expect(outcomeOfCreated({ status: 'approved', failureCode: null }, 'uhd')).toEqual({ quality: 'uhd', state: 'requested' });
    expect(outcomeOfCreated({ status: 'sent', failureCode: null }, 'standard')).toEqual({ quality: 'standard', state: 'requested' });
    expect(outcomeOfCreated({ status: 'failed', failureCode: 'media_request.arr_unreachable' }, 'standard')).toEqual({
      quality: 'standard',
      state: 'error',
      reason: { kind: 'failed', code: 'media_request.arr_unreachable' },
    });
    expect(outcomeOfCreated({ status: 'failed', failureCode: null }, 'standard')).toEqual({ quality: 'standard', state: 'error', reason: { kind: 'failed', code: null } });
  });

  it('shows "already requested" and "already there" as states and keeps every other error', () => {
    expect(outcomeOfError(apiError('media_request.duplicate'), 'uhd')).toEqual({ quality: 'uhd', state: 'duplicate' });
    expect(outcomeOfError(apiError('media_request.already_available'), 'standard')).toEqual({ quality: 'standard', state: 'alreadyAvailable' });
    const quota = apiError('media_request.quota_exceeded');
    expect(outcomeOfError(quota, 'standard')).toEqual({ quality: 'standard', state: 'error', reason: { kind: 'error', error: quota } });
    const network = new TypeError('Failed to fetch');
    expect(outcomeOfError(network, 'standard')).toEqual({ quality: 'standard', state: 'error', reason: { kind: 'error', error: network } });
  });

  it('turns the first code of the local check into the outcome', () => {
    expect(outcomeOfLocal([], 'standard')).toBeNull();
    expect(outcomeOfLocal(['media_request.duplicate'], 'standard')).toEqual({ quality: 'standard', state: 'duplicate' });
    expect(outcomeOfLocal(['media_request.already_available'], 'uhd')).toEqual({ quality: 'uhd', state: 'alreadyAvailable' });
    expect(outcomeOfLocal(['media_request.quota_exceeded', 'media_request.duplicate'], 'standard')).toEqual({
      quality: 'standard',
      state: 'error',
      reason: { kind: 'local', code: 'media_request.quota_exceeded' },
    });
  });

  it('names the text of each done state per quality', () => {
    const keys = (['standard', 'uhd'] as const).flatMap((quality) =>
      (['pending', 'requested', 'duplicate', 'alreadyAvailable'] as const).map((state) => outcomeKey({ quality, state })),
    );
    expect(keys).toEqual([
      'requests.quick.standard.pending',
      'requests.quick.standard.requested',
      'requests.quick.standard.duplicate',
      'requests.quick.standard.alreadyAvailable',
      'requests.quick.uhd.pending',
      'requests.quick.uhd.requested',
      'requests.quick.uhd.duplicate',
      'requests.quick.uhd.alreadyAvailable',
    ]);
  });

  it('drafts a movie without seasons and a show with its open seasons above 0', () => {
    expect(quickDraft(view({}), 'uhd')).toEqual({ kind: 'movie', catalogueId: 'tmdb:603', quality: 'uhd', seasons: [], advanced: null });
    const show = view({ kind: 'show', catalogueId: 'tmdb:1399', seasons: [season(0, 'none'), season(1, 'available'), season(2, 'requested'), season(3, 'none')] });
    expect(quickDraft(show, 'standard')).toEqual({ kind: 'show', catalogueId: 'tmdb:1399', quality: 'standard', seasons: [3], advanced: null });
  });

  it('lists the offered qualities and refines them by the title detail', () => {
    expect(menuChoices(['uhd', 'standard'], undefined)).toEqual([
      { quality: 'standard', blocked: null },
      { quality: 'uhd', blocked: null },
    ]);
    expect(menuChoices(['standard', 'uhd'], view({ rights: rights({ hasDefault4KTarget: false }) }))).toEqual([{ quality: 'standard', blocked: null }]);
    expect(menuChoices(['standard', 'uhd'], view({ availability: { standard: { state: 'requested' }, uhd: none } }))).toEqual([
      { quality: 'standard', blocked: 'requested' },
      { quality: 'uhd', blocked: null },
    ]);
    expect(menuChoices(['uhd'], view({ availability: { standard: { state: 'requested' }, uhd: none } }))).toEqual([{ quality: 'uhd', blocked: null }]);
  });
});
