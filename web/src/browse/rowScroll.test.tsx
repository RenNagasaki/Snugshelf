import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemCard } from '../ui/items';
import { HubRow } from './HomeHubs';
import { rowScrollState, rowScrollStep } from './rowScroll';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

const card = (id: string): ItemCard => ({
  id, libraryId: 'lib', kind: 'movie', title: `Title ${id}`, year: null, indexNumber: null, parentIndexNumber: null, showId: null,
  showTitle: null, poster: null, userState,
});

function services(): AppServices {
  const fetch = () => Promise.resolve(new Response('{}', { status: 404 }));
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
}

const width = { scroll: 0, client: 0 };

/** jsdom hat kein Layout: Breiten der Reihe von Hand, `scrollBy` verschiebt `scrollLeft` und meldet `scroll`. */
function fakeLayout(scroll: number, client: number) {
  width.scroll = scroll;
  width.client = client;
  vi.spyOn(HTMLElement.prototype, 'scrollWidth', 'get').mockImplementation(() => width.scroll);
  vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(() => width.client);
  const scrollBy = vi.fn(function (this: HTMLElement, options: ScrollToOptions) {
    this.scrollLeft += options.left ?? 0;
    this.dispatchEvent(new Event('scroll'));
  });
  Object.defineProperty(HTMLElement.prototype, 'scrollBy', { configurable: true, value: scrollBy });
  return scrollBy;
}

async function renderRow(count: number) {
  const hub = { key: 'recently-added', libraryId: 'lib', items: Array.from({ length: count }, (_, i) => card(String(i))) };
  const root = createRootRoute({ component: () => <HubRow hub={hub} title="Movies" /> });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services()}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  await act(async () => {
    await router.load();
  });
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  Reflect.deleteProperty(HTMLElement.prototype, 'scrollBy');
});

describe('rowScrollState', () => {
  it('offers nothing when the row fits', () => {
    expect(rowScrollState(0, 400, 400)).toEqual({ back: false, forward: false });
    expect(rowScrollState(0, 401, 400)).toEqual({ back: false, forward: false });
  });

  it('offers only forward at the start and only back at the end', () => {
    expect(rowScrollState(0, 1000, 400)).toEqual({ back: false, forward: true });
    expect(rowScrollState(300, 1000, 400)).toEqual({ back: true, forward: true });
    expect(rowScrollState(600, 1000, 400)).toEqual({ back: true, forward: false });
    expect(rowScrollState(599.5, 1000, 400)).toEqual({ back: true, forward: false });
  });

  it('steps a little less than the visible width', () => {
    expect(rowScrollStep(400)).toBe(340);
    expect(rowScrollStep(0)).toBe(1);
  });
});

describe('HubRow scroll buttons', () => {
  it('shows no buttons when the row fits', async () => {
    fakeLayout(400, 400);
    await renderRow(2);
    await new Promise((resolve) => requestAnimationFrame(resolve));
    expect(screen.queryByRole('button', { name: 'Scroll Movies forward' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Scroll Movies back' })).toBeNull();
  });

  it('pages forward and back and disables the button at each end', async () => {
    const scrollBy = fakeLayout(1000, 400);
    await renderRow(10);
    const forward = await screen.findByRole('button', { name: 'Scroll Movies forward' });
    const back = screen.getByRole('button', { name: 'Scroll Movies back' });
    expect(back).toHaveProperty('disabled', true);
    expect(forward).toHaveProperty('disabled', false);
    expect([back.textContent, back.getAttribute('data-tip'), back.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Scroll Movies back', iconPaths.previous]);
    expect([forward.textContent, forward.getAttribute('data-tip'), forward.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Scroll Movies forward', iconPaths.next]);

    fireEvent.click(forward);
    expect(scrollBy).toHaveBeenLastCalledWith({ left: 340, behavior: 'smooth' });
    await waitFor(() => {
      expect(back).toHaveProperty('disabled', false);
    });

    fireEvent.click(forward);
    await waitFor(() => {
      expect(forward).toHaveProperty('disabled', true);
    });

    fireEvent.click(back);
    expect(scrollBy).toHaveBeenLastCalledWith({ left: -340, behavior: 'smooth' });
    await waitFor(() => {
      expect(forward).toHaveProperty('disabled', false);
    });
  });
});
