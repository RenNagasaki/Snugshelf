import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import type { ItemDetail } from '../ui/items';
import type { Recipient, Recommendation, Review } from './api';
import { ItemReviews } from './ItemReviews';
import { recommendTarget, resultKey, reviewStars } from './model';
import { RecommendationsBlock } from './RecommendationsBlock';
import { RecommendButton } from './RecommendButton';
import { withLibraryApi } from '../ui/testLibraryTypes';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(cleanup);

interface Call {
  readonly method: string;
  readonly path: string;
  readonly search: string;
  readonly body: unknown;
}

const json = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

type Handler = (call: Call) => Response | undefined;

function renderWith(node: ReactNode, handler: Handler, auth: { userId?: string; role?: string } = {}) {
  const calls: Call[] = [];
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const call: Call = { method: request.method, path: url.pathname, search: url.search, body: text === '' ? null : (JSON.parse(text) as unknown) };
    calls.push(call);
    return handler(call) ?? json({ status: 404, code: 'request.not_found', title: 'x' }, 404);
  };
  const state: AuthState = { status: 'signedIn', userId: auth.userId ?? 'me', role: auth.role ?? 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = { subscribe: (l: (event: ServerEvent) => void) => (listeners.add(l), () => listeners.delete(l)) } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch) }), events };
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({ component: () => <Outlet /> });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => node });
  const item = createRoute({ getParentRoute: () => root, path: '/item/$id', component: () => <h2>item page</h2> });
  const discover = createRoute({ getParentRoute: () => root, path: '/discover/$kind/$catalogueId', component: () => <h2>discover page</h2> });
  const router = createRouter({ routeTree: root.addChildren([home, item, discover]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  const emit = (type: string) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type, data: '{}' });
    });
  };
  return { calls, emit };
}

const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET').map(({ method, path, body }) => ({ method, path, body }));

const heat = { id: 'item-1', kind: 'movie', title: 'Heat' } as unknown as ItemDetail;

const review = (id: string, authorId: string, name: string, text: string, rating: number | null = null): Review => ({
  id,
  author: { id: authorId, name, avatarUrl: null },
  text,
  rating,
  createdAt: '2026-12-10T10:00:00Z',
  updatedAt: '2026-12-10T10:00:00Z',
});

describe('model', () => {
  it('turns a rating into whole stars and clamps it', () => {
    expect([null, 0, 9, 10, 50, 100, 140].map(reviewStars)).toEqual([null, 0, 0, 1, 3, 5, 5]);
  });

  it('recommends a library item by id, a Discover title by kind and TMDB id, nothing else', () => {
    expect(recommendTarget({ kind: 'movie', catalogueId: 'tmdb:949', itemId: 'item-1' })).toEqual({ itemId: 'item-1' });
    expect(recommendTarget({ kind: 'show', catalogueId: 'tmdb:1399' })).toEqual({ kind: 'show', catalogueId: 'tmdb:1399' });
    expect(recommendTarget({ kind: 'movie', itemId: 'item-1' })).toBeNull();
    expect(recommendTarget({ kind: 'movie', catalogueId: '', itemId: 'item-1' })).toBeNull();
    expect(recommendTarget({ kind: 'episode', catalogueId: 'tmdb:5', itemId: 'ep' })).toBeNull();
  });

  it('names every per-recipient outcome', () => {
    const result = (code: string | null) => ({ userId: 'u', code, recommendationId: null });
    expect([null, 'recommendation.duplicate', 'recommendation.recipient_invalid', 'something.else'].map((c) => resultKey(result(c)))).toEqual([
      'social.recommend.result.sent',
      'social.recommend.result.duplicate',
      'social.recommend.result.invalid',
      'social.recommend.result.failed',
    ]);
  });
});

describe('ItemReviews', () => {
  it('renders nothing for a Discover title or an episode', () => {
    const { container } = render(<ItemReviews title={{ kind: 'movie', catalogueId: 'tmdb:603' }} />);
    expect(container.innerHTML).toBe('');
    const episode = render(<ItemReviews item={{ ...heat, kind: 'episode' }} title={{ kind: 'episode' }} />);
    expect(episode.container.innerHTML).toBe('');
  });

  it('lists reviews with author and stars, and writes the own review', async () => {
    const list = { items: [review('r1', 'ben', 'Ben', 'A classic.', 80)], canWrite: true };
    const { calls } = renderWith(<ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1', catalogueId: 'tmdb:949' }} />, (call) => {
      if (call.method === 'GET' && call.path === '/api/v1/items/item-1/reviews') return json(list);
      if (call.method === 'PUT') {
        list.items = [review('r2', 'me', 'Me', 'Long but good.'), ...list.items];
        return json(list.items[0]);
      }
      return undefined;
    });

    const row = (await screen.findByText('A classic.')).closest('li');
    if (row === null) throw new Error('review row missing');
    expect(within(row).getByText('Ben')).toBeTruthy();
    expect(within(row).getByRole('img', { name: '4 of 5 stars' }).textContent).toBe('★★★★☆');
    expect(within(row).queryByRole('button', { name: /Delete/ })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Write a review' }));
    const field = screen.getByLabelText('Your review');
    fireEvent.change(field, { target: { value: 'x'.repeat(4001) } });
    expect(screen.getByText('4001 of 4000 characters')).toBeTruthy();
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Save' }).disabled).toBe(true);
    fireEvent.change(field, { target: { value: 'Long but good.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await screen.findByText('Long but good.');
    expect(writes(calls)).toEqual([{ method: 'PUT', path: '/api/v1/items/item-1/reviews/me', body: { text: 'Long but good.' } }]);
    expect(screen.queryByLabelText('Your review')).toBeNull();
    expect(screen.getByRole('button', { name: 'Edit your review' })).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Write a review' })).toBeNull();
  });

  it('offers no editor when the caller may not write', async () => {
    renderWith(<ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />, (call) =>
      call.method === 'GET' ? json({ items: [], canWrite: false }) : undefined,
    );
    await screen.findByText('No reviews yet.');
    expect(screen.queryByRole('button', { name: 'Write a review' })).toBeNull();
  });

  it('lets an admin delete a review of someone else in two steps', async () => {
    const list = { items: [review('r1', 'ben', 'Ben', 'Spam.')], canWrite: true };
    const { calls } = renderWith(
      <ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />,
      (call) => {
        if (call.method === 'GET') return json(list);
        if (call.method === 'DELETE') {
          list.items = [];
          return json(null, 204);
        }
        return undefined;
      },
      { userId: 'admin-1', role: 'admin' },
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Delete review by Ben' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    await screen.findByText('No reviews yet.');
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: '/api/v1/reviews/r1', body: null }]);
    expect(screen.queryByRole('button', { name: 'Edit your review' })).toBeNull();
  });
});

describe('RecommendButton', () => {
  it('is hidden without a TMDB id', async () => {
    renderWith(
      <>
        <h2>detail</h2>
        <RecommendButton item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />
      </>,
      () => undefined,
    );
    await screen.findByRole('heading', { name: 'detail' });
    expect(screen.queryByRole('button', { name: 'Recommend' })).toBeNull();
  });

  it('sends to the chosen people with a note and shows each result', async () => {
    const recipients: Recipient[] = [
      { user: { id: 'anna', name: 'Anna', avatarUrl: null }, alreadyRecommended: false },
      { user: { id: 'ben', name: 'Ben', avatarUrl: null }, alreadyRecommended: true },
      { user: { id: 'cleo', name: 'Cleo', avatarUrl: null }, alreadyRecommended: false },
    ];
    const { calls } = renderWith(<RecommendButton title={{ kind: 'show', catalogueId: 'tmdb:1399', name: 'Dark' }} />, (call) => {
      if (call.method === 'GET' && call.path === '/api/v1/recommendations/recipients') return json(recipients);
      if (call.method === 'POST')
        return json({ results: [{ userId: 'anna', code: null, recommendationId: 'rec-1' }, { userId: 'cleo', code: 'recommendation.duplicate', recommendationId: null }] });
      return undefined;
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Recommend' }));
    expect(await screen.findByRole('dialog', { name: 'Recommend Dark' })).toBeTruthy();
    const ben = await screen.findByRole<HTMLInputElement>('checkbox', { name: /Ben/ });
    expect(ben.disabled).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Send recommendation' }));
    expect(screen.getByRole('alert').textContent).toBe('Choose at least one person.');
    expect(writes(calls)).toEqual([]);

    fireEvent.click(screen.getByRole('checkbox', { name: /Anna/ }));
    fireEvent.click(screen.getByRole('checkbox', { name: /Cleo/ }));
    fireEvent.change(screen.getByLabelText('Note (optional)'), { target: { value: 'Watch season 1 first.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Send recommendation' }));

    const status = await screen.findByRole('status');
    expect(within(status).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['Sent to Anna.', 'Cleo already has your recommendation.']);
    expect(writes(calls)).toEqual([
      { method: 'POST', path: '/api/v1/recommendations', body: { itemId: null, kind: 'show', catalogueId: 'tmdb:1399', userIds: ['anna', 'cleo'], note: 'Watch season 1 first.' } },
    ]);
    expect(calls.find((c) => c.path === '/api/v1/recommendations/recipients')?.search).toBe('?kind=show&catalogueId=tmdb%3A1399');
  });
});

describe('RecommendationsBlock', () => {
  const card = { id: 'item-1', libraryId: 'lib', kind: 'movie', title: 'Heat', year: 1995, poster: null } as unknown as NonNullable<Recommendation['item']>;
  const entry = (over: Partial<Recommendation>): Recommendation => ({
    id: 'rec-1',
    from: { id: 'anna', name: 'Anna', avatarUrl: null },
    note: null,
    createdAt: '2026-12-10T10:00:00Z',
    kind: 'movie',
    catalogueId: 'tmdb:949',
    item: null,
    title: null,
    ...over,
  });

  it('is hidden when nothing is open', async () => {
    const { calls } = renderWith(<RecommendationsBlock />, (call) => (call.method === 'GET' ? json([]) : undefined));
    await waitFor(() => {
      expect(calls.length).toBe(1);
    });
    expect(screen.queryByRole('heading', { name: 'Recommended for you' })).toBeNull();
  });

  it('shows library items and Discover titles with sender and note, dismisses one and reloads on a notification', async () => {
    let open = [
      entry({ id: 'rec-1', item: card, note: 'Long but worth it.' }),
      entry({
        id: 'rec-2',
        from: { id: 'ben', name: 'Ben', avatarUrl: null },
        kind: 'movie',
        catalogueId: 'tmdb:603',
        title: { kind: 'movie', catalogueId: 'tmdb:603', title: 'The Matrix', year: 1999, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false },
      }),
    ];
    const { calls, emit } = renderWith(<RecommendationsBlock />, (call) => {
      if (call.method === 'GET') return json(open);
      if (call.method === 'POST' && call.path === '/api/v1/recommendations/rec-1/dismiss') {
        open = open.filter((r) => r.id !== 'rec-1');
        return json(null, 204);
      }
      return undefined;
    });

    const section = await screen.findByRole('region', { name: 'Recommended for you' });
    expect(within(section).getByRole('link', { name: 'Heat' }).getAttribute('href')).toBe('/item/item-1');
    expect(within(section).getByRole('link', { name: 'The Matrix' }).getAttribute('href')).toBe('/discover/movie/tmdb%3A603');
    expect(within(section).getByText('From Anna')).toBeTruthy();
    expect(within(section).getByText('Long but worth it.')).toBeTruthy();

    fireEvent.click(within(section).getByRole('button', { name: 'Hide recommendation of Heat' }));
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'Heat' })).toBeNull();
    });
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/recommendations/rec-1/dismiss', body: null }]);

    const before = calls.filter((c) => c.method === 'GET').length;
    open = [...open, entry({ id: 'rec-3', item: { ...card, id: 'item-2', title: 'Ronin' } })];
    emit('notification');
    expect(await screen.findByRole('link', { name: 'Ronin' })).toBeTruthy();
    expect(calls.filter((c) => c.method === 'GET').length).toBe(before + 1);
  });
});

describe('Report and block (VIEWS.md 8.2)', () => {
  it('offers report and block on foreign reviews only and reports after the confirm step', async () => {
    const list = { items: [review('r1', 'ben', 'Ben', 'Rude.'), review('r2', 'me', 'Me', 'Mine.')], canWrite: true };
    const { calls } = renderWith(<ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />, (call) => {
      if (call.method === 'GET') return json(list);
      if (call.method === 'POST' && call.path === '/api/v1/reviews/r1/report') return json(null, 204);
      return undefined;
    });

    const own = (await screen.findByText('Mine.')).closest('li');
    const foreign = screen.getByText('Rude.').closest('li');
    if (own === null || foreign === null) throw new Error('review row missing');
    expect(within(own).queryByRole('button', { name: /Report|Block/ })).toBeNull();

    fireEvent.click(within(foreign).getByRole('button', { name: 'Report review by Ben' }));
    expect(within(foreign).getByText('Report this review to the admins?')).toBeTruthy();
    expect(writes(calls)).toEqual([]);
    fireEvent.click(within(foreign).getByRole('button', { name: 'Yes, report' }));

    expect((await within(foreign).findByRole('status')).textContent).toBe('Reported. The admins will take a look.');
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/reviews/r1/report', body: null }]);
  });

  it('shows the error of a refused report', async () => {
    renderWith(<ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />, (call) => {
      if (call.method === 'GET') return json({ items: [review('r1', 'ben', 'Ben', 'Rude.')], canWrite: true });
      if (call.method === 'POST') return json({ status: 429, code: 'request.rate_limited', title: 'x' }, 429);
      return undefined;
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Report review by Ben' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, report' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Too many requests at once. Wait a moment and try again.');
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('blocks the author of a review and reloads the reviews without them', async () => {
    const list = { items: [review('r1', 'ben', 'Ben', 'Rude.'), review('r3', 'cleo', 'Cleo', 'Nice.')], canWrite: true };
    const { calls } = renderWith(<ItemReviews item={heat} title={{ kind: 'movie', itemId: 'item-1' }} />, (call) => {
      if (call.method === 'GET') return json(list);
      if (call.method === 'PUT' && call.path === '/api/v1/users/me/blocks/ben') {
        list.items = list.items.filter((r) => r.author.id !== 'ben');
        return json(null, 204);
      }
      return undefined;
    });

    fireEvent.click(await screen.findByRole('button', { name: 'Block Ben' }));
    expect(screen.getByText('Block Ben? You will no longer see reviews and recommendations from Ben.')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Yes, block' }));

    await waitFor(() => {
      expect(screen.queryByText('Rude.')).toBeNull();
    });
    expect(screen.getByText('Nice.')).toBeTruthy();
    expect(writes(calls)).toEqual([{ method: 'PUT', path: '/api/v1/users/me/blocks/ben', body: null }]);
  });

  it('reports and blocks from a recommendation and reloads on user-blocks', async () => {
    let open: Recommendation[] = [
      {
        id: 'rec-1', from: { id: 'anna', name: 'Anna', avatarUrl: null }, note: 'Rude note.', createdAt: '2026-12-10T10:00:00Z', kind: 'movie', catalogueId: 'tmdb:603',
        item: null, title: { kind: 'movie', catalogueId: 'tmdb:603', title: 'The Matrix', year: 1999, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false },
      },
    ];
    const { calls, emit } = renderWith(<RecommendationsBlock />, (call) => {
      if (call.method === 'GET') return json(open);
      if (call.method === 'POST' && call.path === '/api/v1/recommendations/rec-1/report') return json(null, 204);
      if (call.method === 'PUT' && call.path === '/api/v1/users/me/blocks/anna') return json(null, 204);
      return undefined;
    });

    const section = await screen.findByRole('region', { name: 'Recommended for you' });
    fireEvent.click(within(section).getByRole('button', { name: 'Report note by Anna' }));
    expect(within(section).getByText('Report this note to the admins?')).toBeTruthy();
    fireEvent.click(within(section).getByRole('button', { name: 'Yes, report' }));
    await within(section).findByRole('status');
    fireEvent.click(within(section).getByRole('button', { name: 'Block Anna' }));
    fireEvent.click(within(section).getByRole('button', { name: 'Yes, block' }));

    await waitFor(() => {
      expect(writes(calls)).toEqual([
        { method: 'POST', path: '/api/v1/recommendations/rec-1/report', body: null },
        { method: 'PUT', path: '/api/v1/users/me/blocks/anna', body: null },
      ]);
    });
    open = [];
    emit('user-blocks');
    await waitFor(() => {
      expect(screen.queryByRole('region', { name: 'Recommended for you' })).toBeNull();
    });
  });
});
