import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemCard } from '../ui/items';
import type { CarouselMode } from './home';
import { carouselIntervalMs, HomeCarousel } from './HomeBlocks';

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

async function renderCarousel(cards: ItemCard[], mode: CarouselMode = 'newest') {
  const root = createRootRoute({ component: () => <HomeCarousel cards={cards} mode={mode} /> });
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

const title = () => screen.getByRole('heading', { level: 2 }).textContent;

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('HomeCarousel', () => {
  it('moves on after 30 s and wraps around', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await renderCarousel([card('a'), card('b')]);
    expect(title()).toBe('Title a');
    act(() => {
      vi.advanceTimersByTime(carouselIntervalMs - 100);
    });
    expect(title()).toBe('Title a');
    act(() => {
      vi.advanceTimersByTime(200);
    });
    expect(title()).toBe('Title b');
    act(() => {
      vi.advanceTimersByTime(carouselIntervalMs);
    });
    expect(title()).toBe('Title a');
  });

  it('stands still while paused, under the mouse or after a manual step restarts the wait', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    await renderCarousel([card('a'), card('b'), card('c')]);
    fireEvent.click(screen.getByRole('button', { name: 'Pause rotation' }));
    act(() => {
      vi.advanceTimersByTime(carouselIntervalMs * 2);
    });
    expect(title()).toBe('Title a');
    fireEvent.click(screen.getByRole('button', { name: 'Resume rotation' }));

    fireEvent.mouseEnter(screen.getByRole('region'));
    act(() => {
      vi.advanceTimersByTime(carouselIntervalMs * 2);
    });
    expect(title()).toBe('Title a');
    fireEvent.mouseLeave(screen.getByRole('region'));

    fireEvent.click(screen.getByRole('button', { name: 'Previous' }));
    expect(title()).toBe('Title c');
    fireEvent.click(screen.getByRole('button', { name: '2 of 3' }));
    expect(title()).toBe('Title b');
    expect(screen.getByRole('button', { name: '2 of 3' }).getAttribute('aria-current')).toBe('true');
  });

  it('draws pause, resume, previous and next as icon buttons named as before', async () => {
    await renderCarousel([card('a'), card('b')]);
    const icon = (name: string) => {
      const button = screen.getByRole('button', { name });
      return { text: button.textContent, tip: button.getAttribute('data-tip'), d: button.querySelector('path')?.getAttribute('d') };
    };
    expect(icon('Pause rotation')).toEqual({ text: '', tip: 'Pause rotation', d: iconPaths.pause });
    expect(icon('Previous')).toEqual({ text: '', tip: 'Previous', d: iconPaths.previous });
    expect(icon('Next')).toEqual({ text: '', tip: 'Next', d: iconPaths.next });
    fireEvent.click(screen.getByRole('button', { name: 'Pause rotation' }));
    expect(icon('Resume rotation')).toEqual({ text: '', tip: 'Resume rotation', d: iconPaths.play });
  });

  it('leads only to the details page, not straight into playback', async () => {
    await renderCarousel([card('a'), card('b')]);
    expect(screen.getByRole('link', { name: 'Details' }).getAttribute('href')).toBe('/item/a');
    expect(screen.queryByRole('link', { name: 'Play' })).toBeNull();
  });

  it('shows one slide without controls and nothing without cards', async () => {
    await renderCarousel([card('a')]);
    expect(title()).toBe('Title a');
    expect(screen.queryByRole('button', { name: 'Next' })).toBeNull();
    cleanup();
    await renderCarousel([]);
    expect(screen.queryByRole('region')).toBeNull();
  });

  it('names eyebrow and region after the mode the server picked with (D152)', async () => {
    await renderCarousel([card('a')], 'random');
    expect(screen.getByRole('region', { name: 'Picked from your shelf' })).toBeDefined();
    expect(screen.getByText('Picked from your shelf').className).toBe('stage-eyebrow');
    expect(screen.queryByText('New on your shelf')).toBeNull();
    cleanup();
    await renderCarousel([card('a')], 'newest');
    expect(screen.getByRole('region', { name: 'New on your shelf' })).toBeDefined();
    expect(screen.getByText('New on your shelf').className).toBe('stage-eyebrow');
    expect(screen.queryByText('Picked from your shelf')).toBeNull();
  });
});
