import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Link, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ServicesProvider, type AppServices } from '../../app/context';
import type { AuthSession } from '../../auth/session';
import type { EventHub } from '../../events/eventHub';
import type { ServerEvent } from '../../events/sse';
import { initI18n } from '../../i18n';
import { iconPaths } from '../icons';
import { bindSidebarEvents, remember, saveDelayMs } from './api';
import type { SidebarLink } from './order';
import { SidebarList } from './SidebarList';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const link = (key: string, label: string): SidebarLink => ({ key, label, link: <Link to="/">{label}</Link> });
const defaults = [link('home', 'For you'), link('discover', 'Browse'), link('library:m', 'Movies'), link('playlists', 'Playlists')];

let current: readonly SidebarLink[] = [];
const listeners = new Set<() => void>();
const linksStore = {
  subscribe: (listener: () => void) => (listeners.add(listener), () => listeners.delete(listener)),
  get: () => current,
};
function setLinks(links: readonly SidebarLink[]) {
  current = links;
  for (const listener of listeners) listener();
}

function Shell() {
  const links = useSyncExternalStore(linksStore.subscribe, linksStore.get);
  return <SidebarList links={links} userId="u1" label="Main navigation" />;
}

interface Options {
  readonly saved?: readonly string[] | null;
  readonly put?: (order: readonly string[]) => Response;
  readonly meHangs?: boolean;
  readonly onKeyDown?: () => void;
}

function renderList({ saved = [], put = (order) => json({ order }), meHangs = false, onKeyDown }: Options = {}) {
  current = defaults;
  const puts: (readonly string[])[] = [];
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/users/me') return meHangs ? new Promise<Response>(() => undefined) : json({ id: 'u1', name: 'Ada', sidebarOrder: saved });
    const { order } = (await request.json()) as { order: string[] };
    puts.push(order);
    return put(order);
  };
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({
    component: () => (
      <div onKeyDown={onKeyDown}>
        <Shell />
        <Outlet />
      </div>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h2>home</h2> });
  const router = createRouter({ routeTree: root.addChildren([home]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { puts, queryClient };
}

const nav = () => screen.getByRole('navigation', { name: 'Main navigation' });
const shown = () => within(nav()).getAllByRole('link').map((a) => a.textContent);
const rows = () => within(screen.getByRole('list', { name: 'Sidebar order' })).getAllByRole('listitem').map((li) => li.textContent);

beforeAll(async () => {
  await initI18n(['en']);
});

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  localStorage.clear();
});

async function reorderMode() {
  await waitFor(() => {
    expect(shown()).toHaveLength(4);
  });
  fireEvent.click(screen.getByRole('button', { name: 'Customize sidebar' }));
  return screen.getByRole('list', { name: 'Sidebar order' });
}

describe('SidebarList', () => {
  it('renders the default order, then the saved one', async () => {
    renderList({ saved: ['playlists', 'home'] });
    await waitFor(() => {
      expect(shown()).toEqual(['Playlists', 'For you', 'Browse', 'Movies']);
    });
  });

  it('uses the order remembered on this browser while /users/me loads', async () => {
    remember('u1', { order: ['library:m', 'playlists'], pending: false });
    renderList({ meHangs: true });
    await waitFor(() => {
      expect(shown()).toEqual(['Movies', 'Playlists', 'For you', 'Browse']);
    });
  });

  it('arrow keys move a row, announce its place and send one request after the pause', async () => {
    const { puts } = renderList();
    await reorderMode();
    const handle = screen.getByRole('button', { name: 'Move For you' });
    handle.focus();
    fireEvent.keyDown(handle, { key: 'ArrowDown' });
    expect(rows()).toEqual(['Browse', 'For you', 'Movies', 'Playlists']);
    expect(screen.getByRole('status').textContent).toBe('For you, position 2 of 4');
    fireEvent.keyDown(screen.getByRole('button', { name: 'Move For you' }), { key: 'End' });
    expect(rows()).toEqual(['Browse', 'Movies', 'Playlists', 'For you']);
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move For you' }));
    });
    expect(puts).toEqual([]);
    await act(() => vi.advanceTimersByTimeAsync(saveDelayMs));
    expect(puts).toEqual([['discover', 'library:m', 'playlists', 'home']]);
    fireEvent.keyDown(screen.getByRole('button', { name: 'Move Playlists' }), { key: 'Home' });
    expect(rows()).toEqual(['Playlists', 'Browse', 'Movies', 'For you']);
  });

  it('move buttons are disabled at the ends, and focus moves to the other one when a move reaches an end', async () => {
    renderList();
    const look = (name: string) => {
      const button = screen.getByRole('button', { name });
      return [button.textContent, button.getAttribute('data-tip'), button.getAttribute('data-tip-pos'), button.querySelector('path')?.getAttribute('d')];
    };
    await screen.findByRole('button', { name: 'Customize sidebar' });
    expect(look('Customize sidebar')).toEqual(['', 'Customize sidebar', 'below', iconPaths.edit]);
    await reorderMode();
    expect(look('Move Browse up')).toEqual(['', 'Move Browse up', 'below', iconPaths.up]);
    expect(look('Move Browse down')).toEqual(['', 'Move Browse down', 'below', iconPaths.down]);
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Move For you up' }).disabled).toBe(true);
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Move Playlists down' }).disabled).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Move Browse up' }));
    expect(rows()).toEqual(['Browse', 'For you', 'Movies', 'Playlists']);
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move Browse down' }));
    });
    fireEvent.click(screen.getByRole('button', { name: 'Move Movies down' }));
    expect(rows()).toEqual(['Browse', 'For you', 'Playlists', 'Movies']);
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move Movies up' }));
    });
  });

  it('reset sends only the keys of other clients and shows the default order', async () => {
    const { puts } = renderList({ saved: ['playlists', 'app:queue', 'home'] });
    await waitFor(() => {
      expect(shown()[0]).toBe('Playlists');
    });
    fireEvent.click(screen.getByRole('button', { name: 'Customize sidebar' }));
    fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
    expect(rows()).toEqual(['For you', 'Browse', 'Movies', 'Playlists']);
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => {
      expect(puts).toEqual([['app:queue']]);
    });
  });

  it('a rejected order comes back with an error text', async () => {
    renderList({ put: () => json({ code: 'request.invalid', title: 'bad' }, 400) });
    await reorderMode();
    fireEvent.click(screen.getByRole('button', { name: 'Move Browse up' }));
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    expect(await screen.findByRole('alert')).toBeDefined();
    expect(screen.getByRole('alert').textContent).toBe('The order was not saved.');
    expect(shown()).toEqual(['For you', 'Browse', 'Movies', 'Playlists']);
  });

  it('the heading row reads Shelves and ends with the pencil; the reorder mode puts exactly reset and done there', async () => {
    renderList();
    await screen.findByRole('button', { name: 'Customize sidebar' });
    const row = () => {
      const heading = within(nav()).getByText('Shelves').parentElement;
      if (heading === null) throw new Error('no heading row');
      return heading;
    };
    const buttons = () => within(row()).queryAllByRole('button').map((b) => [b.getAttribute('aria-label'), b.querySelector('path')?.getAttribute('d')]);
    expect(row().lastElementChild).toBe(screen.getByRole('button', { name: 'Customize sidebar' }));
    expect(buttons()).toEqual([['Customize sidebar', iconPaths.edit]]);
    await reorderMode();
    expect(buttons()).toEqual([
      ['Reset', iconPaths.restore],
      ['Done', iconPaths.check],
    ]);
    expect(screen.queryByRole('button', { name: 'Customize sidebar' })).toBeNull();
  });

  it('entering the reorder mode focuses the first row, done returns the focus to the pencil', async () => {
    renderList({ saved: ['playlists'] });
    await waitFor(() => {
      expect(shown()[0]).toBe('Playlists');
    });
    fireEvent.click(screen.getByRole('button', { name: 'Customize sidebar' }));
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move Playlists' }));
    });
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Customize sidebar' }));
    });
  });

  it('Escape leaves the reorder mode, focuses the pencil button and does not reach the panel', async () => {
    const outer = vi.fn();
    renderList({ onKeyDown: outer });
    await reorderMode();
    fireEvent.keyDown(screen.getByRole('button', { name: 'Move Browse' }), { key: 'Escape' });
    expect(screen.queryByRole('list', { name: 'Sidebar order' })).toBeNull();
    expect(outer).not.toHaveBeenCalled();
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Customize sidebar' }));
    });
  });

  it('a pointer drag past the next midpoint moves the row', async () => {
    const { puts } = renderList();
    const list = await reorderMode();
    within(list)
      .getAllByRole('listitem')
      .forEach((li, i) => {
        li.getBoundingClientRect = () => ({ top: i * 40, height: 40, bottom: i * 40 + 40, left: 0, right: 200, width: 200, x: 0, y: i * 40, toJSON: () => ({}) });
      });
    const handle = screen.getByRole('button', { name: 'Move For you' });
    handle.setPointerCapture = () => undefined;
    fireEvent.pointerDown(handle, { button: 0, clientY: 20, pointerId: 1 });
    fireEvent.pointerMove(handle, { clientY: 105, pointerId: 1 });
    fireEvent.pointerUp(handle, { clientY: 105, pointerId: 1 });
    expect(rows()).toEqual(['Browse', 'Movies', 'For you', 'Playlists']);
    fireEvent.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => {
      expect(puts).toEqual([['discover', 'library:m', 'home', 'playlists']]);
    });
  });

  it('an order from another device re-renders the list', async () => {
    const { queryClient } = renderList();
    await waitFor(() => {
      expect(shown()).toHaveLength(4);
    });
    let listener: (event: ServerEvent) => void = () => undefined;
    bindSidebarEvents({ subscribe: (l) => ((listener = l), () => undefined) }, queryClient);
    act(() => {
      listener({ id: '1', type: 'sidebar-order', data: JSON.stringify({ order: ['library:m'] }) });
    });
    await waitFor(() => {
      expect(shown()).toEqual(['Movies', 'For you', 'Browse', 'Playlists']);
    });
  });

  it('a focused link keeps the focus when the links are rebuilt', async () => {
    renderList();
    await waitFor(() => {
      expect(shown()).toHaveLength(4);
    });
    const movies = within(nav()).getByRole('link', { name: 'Movies' });
    movies.focus();
    act(() => {
      setLinks([link('home', 'For you'), link('discover', 'Browse'), link('library:m', 'Movies'), link('playlists', 'Playlists')]);
    });
    expect(document.activeElement).toBe(within(nav()).getByRole('link', { name: 'Movies' }));
  });
});
