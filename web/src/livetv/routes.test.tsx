import { QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { noSlots } from '../item/slots';
import * as liveTv from '../routes/livetv';
import * as liveTvPlayer from '../routes/livetv-player';
import { rootRoute } from '../routes/root';
import { ServicesProvider } from '../app/context';
import type { AuthState } from '../auth/session';
import { fakeServices, problem, testQueryClient, user } from './testHarness';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const channelId = '0b6f5d1e-3c2a-4c55-9a51-7d2e8f1a9b3c';

/** Router over both route files of Live TV with a fetch that answers every request 501. */
function renderAt(path: string, auth: AuthState = user) {
  const { services } = fakeServices(() => problem('request.not_implemented', 501), auth);
  const queryClient = testQueryClient();
  const router = createRouter({
    routeTree: rootRoute.addChildren([...liveTv.routes, ...liveTvPlayer.routes]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav: liveTv.nav, slots: noSlots, queryClient, services },
  });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

const marker = async (name: string) =>
  waitFor(() => {
    const element = document.querySelector(`[data-page="${name}"]`);
    expect(element).not.toBeNull();
    return element;
  });

describe('Live TV routes', () => {
  it.each([
    ['/livetv', 'livetv-list', 'Live TV'],
    ['/livetv/guide', 'livetv-guide', 'Guide'],
    ['/livetv/channels', 'livetv-manage', 'Manage channels'],
    ['/livetv/channels/new', 'livetv-channel-new', 'New channel'],
    [`/livetv/channels/${channelId}`, 'livetv-channel', 'Channel settings'],
    [`/livetv/channels/${channelId}/schedule`, 'livetv-schedule', 'Schedule'],
    ['/livetv/fillers', 'livetv-fillers', 'Filler presets'],
    ['/livetv/clips?libraryId=lib-1&tag=bumper&q=intro', 'livetv-clips', 'Clip tags'],
  ])('%s renders the page marked %s with its title before any answer', async (path, name, title) => {
    renderAt(path);
    const page = await marker(name);
    expect(document.querySelectorAll('[data-page]')).toHaveLength(1);
    expect(within(page as HTMLElement).getByRole('heading', { level: 2 }).textContent).toBe(title);
  });

  it('keeps /livetv/<uuid> for the player of area livetv-player', async () => {
    renderAt(`/livetv/${channelId}`);
    await waitFor(() => {
      expect(document.querySelector('.livetv-player')).not.toBeNull();
    });
    expect(document.querySelector('[data-page]')).toBeNull();
  });

  it('keeps a numeric looking tag of the search params as text', async () => {
    const router = renderAt('/livetv/clips?libraryId=lib-1&tag=123');
    await marker('livetv-clips');
    expect(router.state.matches.at(-1)?.search).toEqual({ libraryId: 'lib-1', tag: '123' });
  });
});

describe('Live TV navigation', () => {
  it('adds "Live TV" (8) and "Guide" (9) to the group main for signed-in users', () => {
    expect(liveTv.nav.map((entry) => [entry.order, entry.group, entry.visible])).toEqual([
      [8, 'main', 'signedIn'],
      [9, 'main', 'signedIn'],
    ]);
  });

  it('marks only "Guide" as current on /livetv/guide and "Live TV" only on /livetv itself', async () => {
    renderAt('/livetv/guide');
    await marker('livetv-guide');
    const nav = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).getAllByRole('link').map((a) => [a.textContent, a.getAttribute('href'), a.getAttribute('aria-current')])).toEqual([
      ['Live TV', '/livetv', null],
      ['Guide', '/livetv/guide', 'page'],
    ]);
    cleanup();

    renderAt('/livetv');
    await marker('livetv-list');
    const list = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(list).getByRole('link', { name: 'Live TV' }).getAttribute('aria-current')).toBe('page');
    expect(within(list).getByRole('link', { name: 'Guide' }).getAttribute('aria-current')).toBeNull();
  });

  it('shows neither entry to signed-out visitors', async () => {
    renderAt('/livetv', { status: 'signedOut', revoked: false });
    await waitFor(() => {
      expect(screen.getByRole('navigation', { name: 'Main navigation' })).toBeDefined();
    });
    expect(screen.queryByRole('link', { name: 'Live TV' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Guide' })).toBeNull();
  });
});
