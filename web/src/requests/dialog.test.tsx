import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import type { ItemDetail } from '../ui/items';
import type { DiscoverSeasonView, QualityState, RequestTargetOptions } from './model';
import { CardRequestButton, ItemRequestAction } from './RequestButton';
import { AvailabilityBadges } from './AvailabilityBadges';
import { RequestDialog } from './RequestDialog';
import { json, me, problem, renderWith, requestView, rights, titleView, writes, type Call } from './testHarness';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const titlePath = (kind: string, id: string) => `/api/v1/discover/${kind}/${id}`;

function season(number: number, standard: QualityState, uhd: QualityState = 'none'): DiscoverSeasonView {
  return { number, name: null, episodeCount: number === 0 ? 1 : 8, airDate: null, standard, uhd };
}

function dialog(props: { kind?: 'movie' | 'show'; tmdbId?: string; preferred?: 'standard' | 'uhd' } = {}) {
  return function Page() {
    return (
      <RequestDialog
        kind={props.kind ?? 'movie'}
        tmdbId={props.tmdbId ?? '603'}
        title={props.kind === 'show' ? 'Game of Thrones' : 'The Matrix'}
        {...(props.preferred === undefined ? {} : { preferred: props.preferred })}
        onClose={() => undefined}
      />
    );
  };
}

/** The dialog once the title detail has loaded (the form has its own Cancel button). */
async function loaded(name: string): Promise<HTMLElement> {
  const form = await screen.findByRole('dialog', { name });
  await within(form).findByRole('button', { name: 'Cancel' });
  return form;
}

const created = (body: unknown) => (call: Call) => (call.method === 'POST' && call.path === '/api/v1/requests' ? json(body) : undefined);

describe('request dialog', () => {
  it('requests a movie in standard and says it waits for approval', async () => {
    const { calls } = renderWith(dialog(), {
      routes: { [titlePath('movie', '603')]: titleView() },
      handler: created(requestView({ status: 'pending' })),
    });
    const form = await loaded('Request The Matrix');
    expect(within(form).getByRole<HTMLInputElement>('radio', { name: 'Standard' }).checked).toBe(true);
    expect(within(form).queryByRole('radio', { name: '4K' })).toBeNull();
    expect(within(form).getByText('An admin approves it first.')).toBeDefined();
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect((await within(form).findByRole('status')).textContent).toContain('Requested. It waits for approval.');
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'movie', tmdbId: '603', is4K: false } }]);
  });

  it('offers 4K only with the right and a 4K default, starts at the preferred quality and tells auto-approval', async () => {
    const view = titleView({ availability: { standard: { state: 'available' }, uhd: { state: 'none' } }, rights: rights({ canRequest4K: true, hasDefault4KTarget: true, autoApprove4K: true }) });
    const { calls } = renderWith(dialog({ preferred: 'uhd' }), {
      routes: { [titlePath('movie', '603')]: view },
      handler: created(requestView({ status: 'sent', is4K: true })),
    });
    const form = await loaded('Request The Matrix');
    const standard = within(form).getByRole<HTMLInputElement>('radio', { name: /^Standard/ });
    expect(standard.disabled).toBe(true);
    expect(standard.closest('label')?.textContent).toBe('Standardalready on the shelf');
    expect(within(form).getByRole<HTMLInputElement>('radio', { name: '4K' }).checked).toBe(true);
    expect(within(form).getByText('It goes straight to the download.')).toBeDefined();
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect((await within(form).findByRole('status')).textContent).toContain('Requested. It is on its way.');
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'movie', tmdbId: '603', is4K: true } }]);
  });

  it('hides 4K without a 4K default request target', async () => {
    renderWith(dialog({ preferred: 'uhd' }), { routes: { [titlePath('movie', '603')]: titleView({ rights: rights({ canRequest4K: true, hasDefault4KTarget: false }) }) } });
    const form = await loaded('Request The Matrix');
    expect(within(form).getAllByRole('radio').map((r) => r.getAttribute('value'))).toEqual(['standard']);
  });

  it('disables present and requested seasons, preselects all open seasons above 0 and sends the ticked ones', async () => {
    const view = titleView({
      kind: 'show',
      tmdbId: '1399',
      title: 'Game of Thrones',
      seasons: [season(0, 'none'), season(1, 'available'), season(2, 'requested'), season(3, 'none'), season(4, 'partial')],
    });
    const { calls } = renderWith(dialog({ kind: 'show', tmdbId: '1399' }), {
      routes: { [titlePath('show', '1399')]: view },
      handler: created(requestView({ kind: 'show', title: 'Game of Thrones', status: 'sent', seasons: [3] })),
    });
    const form = await loaded('Request Game of Thrones');
    const box = (name: RegExp) => within(form).getByRole<HTMLInputElement>('checkbox', { name });
    expect([box(/^Season 1/).disabled, box(/^Season 2/).disabled, box(/^Season 3/).disabled, box(/^Season 4/).disabled]).toEqual([true, true, false, false]);
    expect(box(/^Season 1/).closest('label')?.textContent).toBe('Season 18 episodeson your shelf');
    expect(box(/^Season 4/).closest('label')?.textContent).toBe('Season 48 episodespartly on your shelf');
    expect([box(/^Specials/).checked, box(/^Season 3/).checked, box(/^Season 4/).checked, box(/^All seasons/).checked]).toEqual([false, true, true, true]);

    fireEvent.click(box(/^Season 4/));
    expect(box(/^All seasons/).checked).toBe(false);
    fireEvent.click(box(/^Specials/));
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    const status = await within(form).findByRole('status');
    expect(status.textContent).toContain('Requested. It is on its way.');
    expect(status.textContent).toContain('Requested seasons: 3');
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'show', tmdbId: '1399', is4K: false, seasons: [0, 3] } }]);
  });

  it('"All seasons" unticks every open season, and no season blocks sending with season_invalid', async () => {
    const view = titleView({ kind: 'show', tmdbId: '1399', seasons: [season(1, 'none'), season(2, 'none')] });
    const { calls } = renderWith(dialog({ kind: 'show', tmdbId: '1399' }), { routes: { [titlePath('show', '1399')]: view } });
    const form = await loaded('Request Game of Thrones');
    fireEvent.click(within(form).getByRole('checkbox', { name: 'All seasons' }));
    expect(within(form).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([false, false, false]);
    expect(within(form).getByRole('alert').textContent).toBe('Choose at least one season that exists.');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(true);
    fireEvent.click(within(form).getByRole('checkbox', { name: 'All seasons' }));
    expect(within(form).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([true, true, true]);
    expect(writes(calls)).toEqual([]);
  });

  it('shows the remaining quota and blocks a request beyond it', async () => {
    const view = titleView({ kind: 'show', tmdbId: '1399', seasons: [season(1, 'none'), season(2, 'none'), season(3, 'none')], rights: rights({ showQuotaRemaining: 2 }) });
    renderWith(dialog({ kind: 'show', tmdbId: '1399' }), { routes: { [titlePath('show', '1399')]: view } });
    const form = await loaded('Request Game of Thrones');
    expect(within(form).getByText('Your quota allows 2 more seasons.')).toBeDefined();
    expect(within(form).getByRole('alert').textContent).toBe('Your quota does not cover this. Wait until older requests leave the period.');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(true);
    fireEvent.click(within(form).getByRole('checkbox', { name: /^Season 3/ }));
    expect(within(form).queryByRole('alert')).toBeNull();
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(false);
  });

  it('says so when nothing is left to request', async () => {
    renderWith(dialog(), { routes: { [titlePath('movie', '603')]: titleView({ availability: { standard: { state: 'requested' }, uhd: { state: 'none' } } }) } });
    const form = await loaded('Request The Matrix');
    expect(within(form).getByText('There is nothing left to request here.')).toBeDefined();
    expect(within(form).queryByRole('button', { name: 'Request' })).toBeNull();
  });

  it('shows the server error of a refused request and stays open', async () => {
    renderWith(dialog(), {
      routes: { [titlePath('movie', '603')]: titleView() },
      handler: (call) => (call.method === 'POST' ? problem(409, 'media_request.duplicate') : undefined),
    });
    const form = await loaded('Request The Matrix');
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));
    expect((await within(form).findByRole('alert')).textContent).toBe('This is already requested.');
    expect(within(form).getByRole('button', { name: 'Request' })).toBeDefined();
  });

  it('shows why the title cannot be loaded', async () => {
    renderWith(dialog(), { handler: (call) => (call.path === titlePath('movie', '603') ? problem(503, 'metadata.provider_unavailable') : undefined) });
    const form = await screen.findByRole('dialog', { name: 'Request The Matrix' });
    expect((await within(form).findByRole('alert')).textContent).toBe('A metadata provider cannot be reached.');
  });
});

describe('advanced choices', () => {
  const target = (over: Partial<RequestTargetOptions>): RequestTargetOptions => ({
    targetId: 't1', name: 'Movies HD', isDefault: true, qualityProfileId: 4, rootFolderPath: '/movies', tags: [],
    qualityProfiles: [{ id: 4, name: 'HD-1080p' }, { id: 7, name: 'Ultra' }], rootFolders: ['/movies', '/kids'], availableTags: [{ id: 2, name: 'kids' }],
    error: null, ...over,
  });

  it('sends only the request target and the values the user changed', async () => {
    const options = { targets: [target({}), target({ targetId: 't2', name: 'Kids', isDefault: false, rootFolderPath: '/kids', tags: [2] })] };
    const { calls } = renderWith(dialog(), {
      routes: { [titlePath('movie', '603')]: titleView({ rights: rights({ canRequestAdvanced: true }) }), '/api/v1/requests/options': options },
      handler: created(requestView()),
    });
    const form = await loaded('Request The Matrix');
    fireEvent.click(within(form).getByText('More choices'));
    const targetSelect = await within(form).findByLabelText<HTMLSelectElement>('Request target');
    expect([...targetSelect.options].map((o) => o.textContent)).toEqual(['Movies HD (Default)', 'Kids']);
    fireEvent.change(targetSelect, { target: { value: 't2' } });
    expect(within(form).getByLabelText<HTMLSelectElement>('Root folder').value).toBe('/kids');
    expect(within(form).getByRole<HTMLInputElement>('checkbox', { name: 'kids' }).checked).toBe(true);
    fireEvent.change(within(form).getByLabelText('Quality profile'), { target: { value: '7' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    await within(form).findByRole('status');
    expect(calls.find((c) => c.path === '/api/v1/requests/options')?.search).toBe('?kind=movie&is4K=false');
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'movie', tmdbId: '603', is4K: false, targetId: 't2', qualityProfileId: 7 } }]);
  });

  it('shows the arr error of a request target whose instance does not answer', async () => {
    renderWith(dialog(), {
      routes: {
        [titlePath('movie', '603')]: titleView({ rights: rights({ canRequestAdvanced: true }) }),
        '/api/v1/requests/options': { targets: [target({ error: 'arr.unreachable', qualityProfiles: [], rootFolders: [], availableTags: [] })] },
      },
    });
    const form = await loaded('Request The Matrix');
    fireEvent.click(within(form).getByText('More choices'));
    expect((await within(form).findByRole('alert')).textContent).toBe('The *arr instance cannot be reached.');
    expect(within(form).queryByLabelText('Quality profile')).toBeNull();
  });
});

describe('Discover card button and badges', () => {
  function card(availability: Parameters<typeof AvailabilityBadges>[0]['availability']) {
    return function Page() {
      return (
        <>
          <AvailabilityBadges availability={availability} />
          <CardRequestButton kind="movie" tmdbId="603" title="The Matrix" availability={availability} />
        </>
      );
    };
  }

  it('shows the state per quality and opens the dialog from the request button', async () => {
    const availability = { standard: { state: 'available' as const }, uhd: { state: 'downloading' as const, progress: 0.42 } };
    renderWith(card({ standard: { state: 'none' }, uhd: { state: 'none' } }), {
      routes: { '/api/v1/users/me': me(), [titlePath('movie', '603')]: titleView() },
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Request The Matrix' }));
    expect(await screen.findByRole('dialog', { name: 'Request The Matrix' })).toBeDefined();
    cleanup();

    renderWith(card(availability), { routes: { '/api/v1/users/me': me({ canRequest4K: true }) } });
    expect(await screen.findByText('On your shelf')).toBeDefined();
    expect(screen.getByText('Downloading in 4K 42 %')).toBeDefined();
  });

  it('has no button without a right or when the allowed quality is already there', async () => {
    renderWith(card(undefined), { routes: { '/api/v1/users/me': me({ canRequest: false }) } });
    await screen.findByRole('navigation', { name: 'Main navigation' }).catch(() => undefined);
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Request The Matrix' })).toBeNull();
    });
    cleanup();
    const { calls } = renderWith(card({ standard: { state: 'available' }, uhd: { state: 'none' } }), { routes: { '/api/v1/users/me': me() } });
    await waitFor(() => {
      expect(calls.some((c) => c.path === '/api/v1/users/me')).toBe(true);
    });
    expect(screen.queryByRole('button', { name: 'Request The Matrix' })).toBeNull();
  });
});

describe('item page slot', () => {
  const item = (over: Partial<ItemDetail>): ItemDetail => ({
    id: 'i1', libraryId: 'l1', parentId: null, kind: 'movie', title: 'The Matrix', sortTitle: 'Matrix', originalTitle: null, year: 1999,
    indexNumber: null, parentIndexNumber: null, addedAt: '2026-12-01T00:00:00Z', addedAtSource: null, updatedAt: '2026-12-01T00:00:00Z',
    releaseDate: null, summary: null, rating: null, contentRating: null, ageRating: null, effectiveAgeRating: null, runtimeSeconds: null,
    removedAt: null, reactivatedAt: null, externalIds: { tmdb: '603' }, genres: [], tags: [], collections: [], credits: [], images: [],
    versions: [{ id: 'v1', name: null, width: 1920, height: 1080, videoRange: null }],
    userState: { watched: false, playCount: 0, favorite: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null, watchlist: false },
    lockedFields: null, episodeOrdering: null, version: 1, ...over,
  });
  const slot = (detail: ItemDetail) =>
    function Page() {
      return <ItemRequestAction item={detail} />;
    };

  it('offers "Request in 4K" for a movie without a 4K version and opens the dialog at 4K', async () => {
    const view = titleView({ availability: { standard: { state: 'available' }, uhd: { state: 'none' } }, rights: rights({ canRequest4K: true, hasDefault4KTarget: true }) });
    renderWith(slot(item({})), { routes: { '/api/v1/users/me': me({ canRequest4K: true }), [titlePath('movie', '603')]: view } });
    fireEvent.click(await screen.findByRole('button', { name: 'Request in 4K' }));
    const form = await loaded('Request The Matrix');
    expect(within(form).getByRole<HTMLInputElement>('radio', { name: '4K' }).checked).toBe(true);
    expect(screen.queryByRole('button', { name: 'Request missing seasons' })).toBeNull();
  });

  it('offers both buttons for a show and nothing for a 4K movie, without the right or without a TMDB id', async () => {
    renderWith(slot(item({ kind: 'show', title: 'Game of Thrones', versions: [] })), { routes: { '/api/v1/users/me': me({ canRequest4K: true }) } });
    expect(await screen.findByRole('button', { name: 'Request missing seasons' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Request in 4K' })).toBeDefined();
    cleanup();

    for (const [detail, user] of [
      [item({ versions: [{ id: 'v2', name: null, width: 3840, height: 1600, videoRange: null }] }), me({ canRequest4K: true })],
      [item({}), me({ canRequest4K: false })],
      [item({ externalIds: {} }), me({ canRequest4K: true })],
      [item({ kind: 'show' }), me({ isGuest: true, canRequest: true, canRequest4K: true })],
    ] as const) {
      const { calls } = renderWith(slot(detail), { routes: { '/api/v1/users/me': user } });
      await waitFor(() => {
        expect(calls.some((c) => c.path === '/api/v1/users/me') || detail.externalIds.tmdb === undefined).toBe(true);
      });
      expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
      cleanup();
    }
  });
});
