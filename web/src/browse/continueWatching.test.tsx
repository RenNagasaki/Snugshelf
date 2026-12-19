import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import type { ItemCard } from '../ui/items';
import { ContinueWatching } from './HomeBlocks';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

const card = (id: string): ItemCard => ({
  id, libraryId: 'lib', kind: 'movie', title: `Title ${id}`, year: null, indexNumber: null, parentIndexNumber: null, showId: null,
  showTitle: null, poster: null, userState,
});

function services(): AppServices {
  const fetch = () => Promise.resolve(new Response(JSON.stringify({ code: 'item.not_found', status: 404, title: 'x' }), { status: 404 }));
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
}

async function renderBlock(cards: ItemCard[]) {
  const root = createRootRoute({ component: () => <ContinueWatching cards={cards} /> });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  const view = render(
    <ServicesProvider services={services()}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  await act(async () => {
    await router.load();
  });
  return view;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('ContinueWatching', () => {
  it('shows the newest entry large plus exactly three more and no further list', async () => {
    const { container } = await renderBlock(['a', 'b', 'c', 'd', 'e', 'f'].map(card));

    const region = screen.getByRole('region', { name: 'Within reach' });
    expect(within(region).getAllByRole('list')).toHaveLength(1);
    const entries = within(region).getAllByRole('listitem');
    expect(entries.map((entry) => entry.textContent)).toEqual(['Title a', 'Title b', 'Title c', 'Title d']);
    expect(entries.map((entry) => entry.className)).toEqual(['continue-feature', 'continue-row', 'continue-row', 'continue-row']);
    expect(container.querySelectorAll('a')).toHaveLength(4);
  });

  it('renders nothing without an entry', async () => {
    const { container } = await renderBlock([]);

    expect(container.querySelector('section')).toBeNull();
  });
});
