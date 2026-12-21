import { itemSlotProps } from '../item/slots';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import type { ItemDetail } from '../ui/items';
import { useDiscoverTitle } from './api';
import { AvailabilityBadges } from './AvailabilityBadges';
import type { Availability, DiscoverSeasonView, DiscoverTitleView, QualityState } from './model';
import { CardRequestButton, ItemRequestAction } from './RequestButton';
import { held, json, me, problem, renderWith, requestView, rights, titlePath, titleView, writes, type Call, type Handler } from './testHarness';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const isPost = (call: Call) => call.method === 'POST' && call.path === '/api/v1/requests';
const created = (body: unknown): Handler => (call) => (isPost(call) ? json(body) : undefined);
const refused = (code: string): Handler => (call) => (isPost(call) ? problem(409, code) : undefined);

function season(number: number, standard: QualityState, uhd: QualityState = 'none'): DiscoverSeasonView {
  return { number, name: null, episodeCount: 8, airDate: null, standard, uhd };
}

const both = () => me({ canRequest4K: true });
const withUhd = (over: Partial<DiscoverTitleView> = {}) => titleView({ rights: rights({ canRequest4K: true, hasDefault4KTarget: true }), ...over });

function card(availability: Availability | undefined = { standard: { state: 'none' }, uhd: { state: 'none' } }, kind: 'movie' | 'show' = 'movie') {
  const catalogueId = kind === 'movie' ? 'tmdb:603' : 'tmdb:1399';
  const title = kind === 'movie' ? 'The Matrix' : 'Game of Thrones';
  return function Page() {
    return <CardRequestButton kind={kind} catalogueId={catalogueId} title={title} availability={availability} />;
  };
}

/** A card whose availability comes from the title detail, as the Discover list refreshes after a request. */
function liveCard() {
  return function Page() {
    const detail = useDiscoverTitle('movie', 'tmdb:603');
    return <CardRequestButton kind="movie" catalogueId="tmdb:603" title="The Matrix" availability={detail.data?.availability} />;
  };
}

const toggle = (name = 'Request The Matrix') => screen.findByRole('button', { name });
const menuEntries = () => screen.getAllByRole<HTMLButtonElement>('button').filter((b) => b.closest('.request-menu') !== null);

async function openMenu(name?: string) {
  fireEvent.click(await toggle(name));
  await screen.findByRole('button', { name: 'Custom' });
}

describe('request menu', () => {
  it('lists Standard, 4K and Custom and closes on Escape and on a click outside', async () => {
    renderWith(card(), { routes: { '/api/v1/users/me': both(), [titlePath('movie', 'tmdb:603')]: withUhd() } });
    const button = await toggle();
    expect(button.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(button);
    await screen.findByRole('button', { name: 'Custom' });
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(menuEntries().map((b) => b.textContent)).toEqual(['Standard', '4K', 'Custom']);

    fireEvent.keyDown(screen.getByRole('button', { name: 'Standard' }), { key: 'Escape' });
    expect(screen.queryByRole('button', { name: 'Custom' })).toBeNull();
    expect(document.activeElement).toBe(button);

    fireEvent.click(button);
    await screen.findByRole('button', { name: 'Custom' });
    fireEvent.pointerDown(document.body);
    expect(screen.queryByRole('button', { name: 'Custom' })).toBeNull();
  });

  it('hides 4K once the detail shows no 4K default request target, and disables a requested quality', async () => {
    renderWith(card(), {
      routes: { '/api/v1/users/me': both(), [titlePath('movie', 'tmdb:603')]: titleView({ availability: { standard: { state: 'requested' }, uhd: { state: 'none' } }, rights: rights({ canRequest4K: true }) }) },
    });
    await openMenu();
    await waitFor(() => {
      expect(menuEntries().map((b) => [b.textContent, b.disabled])).toEqual([
        ['Standard already requested', true],
        ['Custom', false],
      ]);
    });
  });
});

describe('quick request', () => {
  it('requests a movie in standard with the default request target and shows that it waits for approval', async () => {
    const { calls } = renderWith(card(), {
      routes: { '/api/v1/users/me': me(), [titlePath('movie', 'tmdb:603')]: titleView() },
      handler: created(requestView({ status: 'pending' })),
    });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));

    expect(await toggle('Waiting for approval The Matrix')).toBeDefined();
    expect(screen.getByRole('status').textContent).toBe('Waiting for approval');
    expect(screen.queryByRole('alert')).toBeNull();
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'movie', catalogueId: 'tmdb:603', is4K: false } }]);
  });

  it('requests a show in 4K with its open seasons above 0', async () => {
    const view = withUhd({ kind: 'show', catalogueId: 'tmdb:1399', title: 'Game of Thrones', seasons: [season(0, 'none'), season(1, 'none', 'available'), season(2, 'none')] });
    const { calls } = renderWith(card(undefined, 'show'), {
      routes: { '/api/v1/users/me': both(), [titlePath('show', 'tmdb:1399')]: view },
      handler: created(requestView({ kind: 'show', is4K: true, status: 'sent', seasons: [2] })),
    });
    await openMenu('Request Game of Thrones');
    fireEvent.click(screen.getByRole('button', { name: '4K' }));

    expect(await toggle('Requested in 4K Game of Thrones')).toBeDefined();
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'show', catalogueId: 'tmdb:1399', is4K: true, seasons: [2] } }]);
  });

  it('is busy from the click until the answer, sends once and keeps the focus', async () => {
    const detail = held();
    const post = held();
    const { calls } = renderWith(card(), {
      routes: { '/api/v1/users/me': me() },
      handler: (call) => (call.path === titlePath('movie', 'tmdb:603') ? detail.response : isPost(call) ? post.response : undefined),
    });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    const button = await toggle();
    expect(document.activeElement).toBe(button);
    expect(button.getAttribute('aria-busy')).toBe('true');
    expect(button.getAttribute('aria-disabled')).toBe('true');
    expect(button.querySelector('.request-spinner')).not.toBeNull();
    expect(screen.getByRole('status').textContent).toBe('Sending …');
    fireEvent.click(button);
    expect(button.getAttribute('aria-expanded')).toBe('false');

    detail.release(json(titleView()));
    await waitFor(() => {
      expect(writes(calls)).toHaveLength(1);
    });
    expect(button.getAttribute('aria-busy')).toBe('true');
    post.release(json(requestView({ status: 'sent' })));

    expect(await toggle('Requested The Matrix')).toBe(button);
    expect(button.getAttribute('aria-busy')).toBe('false');
    expect(button.querySelector('.request-spinner')).toBeNull();
    expect(writes(calls)).toHaveLength(1);
  });

  it('shows "already requested" and "already there" as states, not as errors', async () => {
    renderWith(card(), { routes: { '/api/v1/users/me': me(), [titlePath('movie', 'tmdb:603')]: titleView() }, handler: refused('media_request.duplicate') });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    expect(await toggle('Already requested The Matrix')).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
    cleanup();

    renderWith(card(), { routes: { '/api/v1/users/me': me(), [titlePath('movie', 'tmdb:603')]: titleView() }, handler: refused('media_request.already_available') });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    expect(await toggle('Already on your shelf The Matrix')).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it.each([
    ['a refused quota', refused('media_request.quota_exceeded'), 'Your quota does not cover this. Wait until older requests leave the period.'],
    ['a failed send', created(requestView({ status: 'failed', failureCode: 'media_request.arr_unreachable' })), 'Sonarr or Radarr cannot be reached.'],
    ['a failed send without a code', created(requestView({ status: 'failed', failureCode: null })), 'Sending failed. An admin takes a look.'],
    ['a lost connection', (call: Call) => (isPost(call) ? Promise.reject(new TypeError('Failed to fetch')) : undefined), 'The server cannot be reached. Check the connection and reload the page.'],
  ])('shows the red cross and the text of %s below the button', async (_name, handler, text) => {
    renderWith(card(), { routes: { '/api/v1/users/me': me(), [titlePath('movie', 'tmdb:603')]: titleView() }, handler });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    expect((await screen.findByRole('alert')).textContent).toBe(text);
    const button = await toggle();
    expect(button.querySelector('.request-state-error')).not.toBeNull();
  });

  it('posts nothing when the title cannot be loaded or the quota does not cover the open seasons', async () => {
    const first = renderWith(card(), {
      routes: { '/api/v1/users/me': me() },
      handler: (call) => (call.path === titlePath('movie', 'tmdb:603') ? problem(503, 'metadata.provider_unavailable') : undefined),
    });
    fireEvent.click(await toggle());
    fireEvent.click(await screen.findByRole('button', { name: 'Standard' }));
    expect((await screen.findByRole('alert')).textContent).toBe('A metadata provider cannot be reached.');
    expect(writes(first.calls)).toEqual([]);
    cleanup();

    const view = titleView({ kind: 'show', catalogueId: 'tmdb:1399', seasons: [season(1, 'none'), season(2, 'none'), season(3, 'none')], rights: rights({ showQuotaRemaining: 2 }) });
    const second = renderWith(card(undefined, 'show'), { routes: { '/api/v1/users/me': me(), [titlePath('show', 'tmdb:1399')]: view } });
    await openMenu('Request Game of Thrones');
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Your quota does not cover this. Wait until older requests leave the period.');
    expect(writes(second.calls)).toEqual([]);
  });

  it('stays after a success when the card no longer offers a request, with what is left in its menu', async () => {
    let requested = false;
    const view = () => withUhd({ availability: { standard: { state: requested ? 'requested' : 'none' }, uhd: { state: 'none' } } });
    renderWith(liveCard(), {
      routes: { '/api/v1/users/me': both() },
      handler: (call) => {
        if (call.path === titlePath('movie', 'tmdb:603')) return json(view());
        if (!isPost(call)) return undefined;
        requested = true;
        return json(requestView({ status: 'sent' }));
      },
    });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    const button = await toggle('Requested The Matrix');
    fireEvent.click(button);
    await waitFor(() => {
      expect(menuEntries().map((b) => [b.textContent, b.disabled])).toEqual([
        ['Standard already requested', true],
        ['4K', false],
        ['Custom', false],
      ]);
    });
  });

  it('turns inert when nothing is left after a success', async () => {
    let requested = false;
    renderWith(liveCard(), {
      routes: { '/api/v1/users/me': me() },
      handler: (call) => {
        if (call.path === titlePath('movie', 'tmdb:603')) return json(titleView({ availability: { standard: { state: requested ? 'requested' : 'none' }, uhd: { state: 'none' } } }));
        if (!isPost(call)) return undefined;
        requested = true;
        return json(requestView({ status: 'pending' }));
      },
    });
    await openMenu();
    fireEvent.click(screen.getByRole('button', { name: 'Standard' }));
    const button = await toggle('Waiting for approval The Matrix');
    await waitFor(() => {
      expect(button.getAttribute('aria-disabled')).toBe('true');
    });
    fireEvent.click(button);
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });
});

describe('custom request', () => {
  it('opens the dialog, sends its submit through the button and closes', async () => {
    const view = titleView({ kind: 'show', catalogueId: 'tmdb:1399', title: 'Game of Thrones', seasons: [season(1, 'none'), season(2, 'none')] });
    const { calls } = renderWith(card(undefined, 'show'), {
      routes: { '/api/v1/users/me': me(), [titlePath('show', 'tmdb:1399')]: view },
      handler: created(requestView({ kind: 'show', status: 'pending', seasons: [2] })),
    });
    await openMenu('Request Game of Thrones');
    fireEvent.click(screen.getByRole('button', { name: 'Custom' }));
    const form = await screen.findByRole('dialog', { name: 'Request Game of Thrones' });
    fireEvent.click(await within(form).findByRole('checkbox', { name: /^Season 1/ }));
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect(await toggle('Waiting for approval Game of Thrones')).toBeDefined();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests', body: { kind: 'show', catalogueId: 'tmdb:1399', is4K: false, seasons: [2] } }]);
  });

  it('keeps the dialog open on a local error and sends nothing', async () => {
    const view = titleView({ kind: 'show', catalogueId: 'tmdb:1399', title: 'Game of Thrones', seasons: [season(1, 'none'), season(2, 'none')] });
    const { calls } = renderWith(card(undefined, 'show'), { routes: { '/api/v1/users/me': me(), [titlePath('show', 'tmdb:1399')]: view } });
    await openMenu('Request Game of Thrones');
    fireEvent.click(screen.getByRole('button', { name: 'Custom' }));
    const form = await screen.findByRole('dialog', { name: 'Request Game of Thrones' });
    fireEvent.click(await within(form).findByRole('checkbox', { name: 'All seasons' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));
    expect(within(form).getByRole('alert').textContent).toBe('Choose at least one season that exists.');
    expect(screen.getByRole('dialog', { name: 'Request Game of Thrones' })).toBe(form);
    expect(writes(calls)).toEqual([]);
  });
});

describe('Discover card', () => {
  it('shows the state per quality beside the button', async () => {
    const availability: Availability = { standard: { state: 'available' }, uhd: { state: 'downloading', progress: 0.42 } };
    function Page() {
      return (
        <>
          <AvailabilityBadges availability={availability} />
          <CardRequestButton kind="movie" catalogueId="tmdb:603" title="The Matrix" availability={availability} />
        </>
      );
    }
    renderWith(Page, { routes: { '/api/v1/users/me': both() } });
    expect(await screen.findByText('On your shelf')).toBeDefined();
    expect(screen.getByText('Being added in 4K 42 %')).toBeDefined();
  });

  it('has no button without a right or when the allowed quality is already there', async () => {
    const first = renderWith(card(undefined), { routes: { '/api/v1/users/me': me({ canRequest: false }) } });
    await waitFor(() => {
      expect(first.calls.some((c) => c.path === '/api/v1/users/me')).toBe(true);
    });
    expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
    cleanup();
    const { calls } = renderWith(card({ standard: { state: 'available' }, uhd: { state: 'none' } }), { routes: { '/api/v1/users/me': me() } });
    await waitFor(() => {
      expect(calls.some((c) => c.path === '/api/v1/users/me')).toBe(true);
    });
    expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
  });
});

describe('item page slot', () => {
  const item = (over: Partial<ItemDetail>): ItemDetail => ({
    id: 'i1', libraryId: 'l1', parentId: null, kind: 'movie', title: 'The Matrix', sortTitle: 'Matrix', originalTitle: null, year: 1999,
    indexNumber: null, parentIndexNumber: null, addedAt: '2026-12-01T00:00:00Z', addedAtSource: null, addedAtProvider: null, updatedAt: '2026-12-01T00:00:00Z',
    releaseDate: null, summary: null, rating: null, contentRating: null, ageRating: null, effectiveAgeRating: null, runtimeSeconds: null,
    removedAt: null, reactivatedAt: null, externalIds: { tmdb: '603' }, catalogueId: 'tmdb:603', genres: [], tags: [], collections: [], credits: [], images: [],
    versions: [{ id: 'v1', name: null, width: 1920, height: 1080, videoRange: null }],
    userState: { watched: false, playCount: 0, favorite: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null, watchlist: false },
    lockedFields: null, episodeOrdering: null, version: 1, ...over,
  });
  const slot = (detail: ItemDetail) =>
    function Page() {
      return <ItemRequestAction {...itemSlotProps(detail)} />;
    };

  it('offers a Discover title without a library item from its availability', async () => {
    function Page() {
      return <ItemRequestAction title={{ kind: 'movie', catalogueId: 'tmdb:603', name: 'The Matrix', availability: { standard: { state: 'available' }, uhd: { state: 'none' } } }} />;
    }
    renderWith(Page, { routes: { '/api/v1/users/me': both(), [titlePath('movie', 'tmdb:603')]: withUhd() } });
    await openMenu('Request The Matrix');
    expect(menuEntries().map((b) => b.textContent)).toEqual(['4K', 'Custom']);
  });

  it('shows no button for a title without a library item and without a TMDB id', async () => {
    function Page() {
      return <ItemRequestAction title={{ kind: 'movie', name: 'The Matrix' }} />;
    }
    const { calls } = renderWith(Page, { routes: { '/api/v1/users/me': both() } });
    await waitFor(() => {
      expect(calls.some((c) => c.path === '/api/v1/users/me')).toBe(true);
    });
    expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
  });

  it('offers a movie with a 1080p version in 4K and Custom, a show in all three', async () => {
    renderWith(slot(item({})), { routes: { '/api/v1/users/me': both(), [titlePath('movie', 'tmdb:603')]: withUhd() } });
    await openMenu();
    expect(menuEntries().map((b) => b.textContent)).toEqual(['4K', 'Custom']);
    cleanup();

    renderWith(slot(item({ kind: 'show', title: 'Game of Thrones', versions: [] })), { routes: { '/api/v1/users/me': both(), [titlePath('show', 'tmdb:603')]: withUhd({ kind: 'show', seasons: [season(1, 'none')] }) } });
    await openMenu('Request Game of Thrones');
    expect(menuEntries().map((b) => b.textContent)).toEqual(['Standard', '4K', 'Custom']);
  });

  it('shows no button for a 4K movie without the standard right, without the 4K right, without a catalogue id or for a guest', async () => {
    for (const [detail, user] of [
      [item({ versions: [{ id: 'v2', name: null, width: 3840, height: 1600, videoRange: null }] }), me({ canRequest: false, canRequest4K: true })],
      [item({}), me({ canRequest4K: false })],
      [item({ externalIds: {}, catalogueId: null }), both()],
      [item({ kind: 'show' }), me({ isGuest: true, canRequest: true, canRequest4K: true })],
    ] as const) {
      const { calls } = renderWith(slot(detail), { routes: { '/api/v1/users/me': user } });
      await waitFor(() => {
        expect(calls.some((c) => c.path === '/api/v1/users/me') || detail.catalogueId === null).toBe(true);
      });
      expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
      cleanup();
    }
  });
});

describe('requestable titles only (D169 (5))', () => {
  const discoverTitle = () =>
    function Page() {
      return <ItemRequestAction title={{ kind: 'movie', catalogueId: 'bookdb:7', name: 'Long Road', availability: { standard: { state: 'none' }, uhd: { state: 'none' } } }} />;
    };

  it('shows the button of a single title page only once the title answers requestable true', async () => {
    const { calls } = renderWith(discoverTitle(), { routes: { '/api/v1/users/me': both(), [titlePath('movie', 'bookdb:7')]: titleView({ catalogueId: 'bookdb:7', title: 'Long Road' }) } });
    await openMenu('Request Long Road');
    expect(calls.filter((c) => c.path === titlePath('movie', 'bookdb:7'))).toHaveLength(1);
  });

  it.each([
    ['requestable false', json(titleView({ catalogueId: 'bookdb:7', requestable: false }))],
    ['requestable absent', json({ ...titleView({ catalogueId: 'bookdb:7' }), requestable: undefined })],
    ['409 feature.unavailable', problem(409, 'feature.unavailable')],
  ])('leaves the button of a single title page out on %s', async (_name, answer) => {
    const { calls } = renderWith(discoverTitle(), {
      routes: { '/api/v1/users/me': both() },
      handler: (call) => (call.path === titlePath('movie', 'bookdb:7') ? answer.clone() : undefined),
    });
    await waitFor(() => {
      expect(calls.some((c) => c.path === titlePath('movie', 'bookdb:7'))).toBe(true);
    });
    await waitFor(() => {
      expect(calls.some((c) => c.path === '/api/v1/users/me')).toBe(true);
    });
    expect(screen.queryByRole('button', { name: /^Request/ })).toBeNull();
  });

  it('removes the card button once the opened title is not requestable, and posts nothing', async () => {
    function Page() {
      return <CardRequestButton kind="movie" catalogueId="bookdb:7" title="Long Road" availability={undefined} />;
    }
    const { calls } = renderWith(Page, { routes: { '/api/v1/users/me': both(), [titlePath('movie', 'bookdb:7')]: titleView({ catalogueId: 'bookdb:7', requestable: false }) } });
    fireEvent.click(await toggle('Request Long Road'));
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Request Long Road' })).toBeNull();
    });
    expect(writes(calls)).toEqual([]);
  });
});
