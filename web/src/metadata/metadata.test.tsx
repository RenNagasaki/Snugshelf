import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import type { components } from '../api/schema.gen';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemDetail } from '../ui/items';
import { AdminContentPage } from './AdminContentPage';
import { FixMatchButton } from './FixMatchButton';
import { json, problem, renderMetadata, type Call, type Handler } from './testHarness';

type Row = components['schemas']['AdminContentRow'];

const libraries = [
  { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
  { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
  { id: 'lib-s', name: 'Shows', type: 'shows', deletingAt: null },
  { id: 'lib-d', name: 'Gone', type: 'movies', deletingAt: '2026-12-01T00:00:00Z' },
];

const row = (over: Partial<Row> = {}): Row => ({
  id: 'i1', libraryId: 'lib-m', kind: 'movie', title: 'Alpha', year: 1999, poster: null, matchState: 'matched', catalogueId: 'tmdb:603',
  addedAt: '2026-12-01T10:00:00Z', ...over,
});

const contentCalls = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.path === '/api/v1/admin/content').map((c) => c.query);

function contentApi(rows: Row[], total = rows.length, extra?: Handler): Handler {
  return (call) => {
    const answer = extra?.(call);
    if (answer !== undefined) return answer;
    if (call.path === '/api/v1/libraries') return json(libraries);
    if (call.path === '/api/v1/admin/content') return json({ items: rows, total, page: Number(call.query.page ?? '1'), pageSize: 50 });
    return undefined;
  };
}

const renderPage = (options: Parameters<typeof renderMetadata>[1]) => renderMetadata((search) => <AdminContentPage search={search} />, options);

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('admin content overview', () => {
  it('lists the rows of the first movie or show library with match state, catalogue id and kind', async () => {
    const { calls } = renderPage({
      handler: contentApi([
        row({ poster: { id: 'p1', kind: 'poster', url: 'api/v1/images/p1?st=x', blurHash: null } }),
        row({ id: 'i2', title: 'Bravo', year: null, matchState: 'manual', catalogueId: null, kind: 'show' }),
        row({ id: 'i3', title: 'Charlie', matchState: 'unmatched', catalogueId: null }),
      ]),
    });
    const table = await screen.findByRole('table', { name: 'Content' });
    const bodyRows = within(table).getAllByRole('row').slice(1);
    expect(bodyRows.map((r) => within(r).getAllByRole('cell').slice(1, 4).map((c) => c.textContent))).toEqual([
      ['1999', 'Matched', 'tmdb:603'],
      ['–', 'Fixed by hand', '–'],
      ['1999', 'Unmatched', '–'],
    ]);
    expect(bodyRows.map((r) => within(r).getByRole('rowheader').textContent)).toEqual(['Alpha · Movie', 'Bravo · Show', 'Charlie · Movie']);
    expect(bodyRows.map((r) => r.querySelector('img')?.getAttribute('src') ?? null)).toEqual(['/base/api/v1/images/p1?st=x&w=160', null, null]);
    const select = screen.getByLabelText('Library');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Movies', 'Shows']);
    expect(contentCalls(calls)).toEqual([{ libraryId: 'lib-m', page: '1', pageSize: '50' }]);
  });

  it('sends library, search, filter, sort and page from the URL', async () => {
    const { calls } = renderPage({ path: '/admin/content?library=lib-s&q=Matrix&unmatched=1&sort=catalogueId&desc=true&page=2', handler: contentApi([row()], 120) });
    await screen.findByRole('table', { name: 'Content' });
    expect(contentCalls(calls)).toEqual([{ libraryId: 'lib-s', query: 'Matrix', unmatched: 'true', sort: 'catalogueId', desc: 'true', page: '2', pageSize: '50' }]);
    expect(screen.getByLabelText<HTMLInputElement>('Search titles').value).toBe('Matrix');
    expect(screen.getByLabelText<HTMLInputElement>('Unmatched only').checked).toBe(true);
    expect(screen.getByRole('columnheader', { name: 'Catalogue ID' }).getAttribute('aria-sort')).toBe('descending');
    expect(screen.getByRole('columnheader', { name: 'Title' }).getAttribute('aria-sort')).toBe('none');
  });

  it('changes sort, filter, library and page through the URL', async () => {
    const harness = renderPage({ path: '/admin/content?page=2', handler: contentApi([row()], 120) });
    await screen.findByText('Page 2 of 3 · 120 titles');

    fireEvent.click(screen.getByRole('button', { name: 'Year' }));
    await waitFor(() => { expect(harness.location().search).toEqual({ sort: 'year' }); });
    fireEvent.click(screen.getByRole('button', { name: 'Year' }));
    await waitFor(() => { expect(harness.location().search).toEqual({ sort: 'year', desc: true }); });

    fireEvent.click(screen.getByLabelText('Unmatched only'));
    await waitFor(() => { expect(harness.location().search).toEqual({ sort: 'year', desc: true, unmatched: true }); });
    fireEvent.change(screen.getByLabelText('Library'), { target: { value: 'lib-s' } });
    await waitFor(() => { expect(harness.location().search).toEqual({ sort: 'year', desc: true, unmatched: true, library: 'lib-s' }); });

    const previous = await screen.findByRole('button', { name: 'Previous page' });
    expect([previous.textContent, previous.querySelector('path')?.getAttribute('d'), (previous as HTMLButtonElement).disabled]).toEqual(['', iconPaths.previous, true]);
    fireEvent.click(screen.getByRole('button', { name: 'Next page' }));
    await waitFor(() => { expect(harness.location().search).toMatchObject({ page: 2 }); });
    await waitFor(() => { expect(contentCalls(harness.calls).at(-1)).toMatchObject({ libraryId: 'lib-s', sort: 'year', desc: 'true', unmatched: 'true', page: '2' }); });
  });

  it('writes the debounced search into the URL and starts on page 1', async () => {
    const harness = renderPage({ path: '/admin/content?page=3', handler: contentApi([row()], 200) });
    fireEvent.change(await screen.findByLabelText('Search titles'), { target: { value: 'amelie' } });
    await waitFor(() => { expect(harness.location().search).toEqual({ q: 'amelie' }); });
    await waitFor(() => { expect(contentCalls(harness.calls).at(-1)).toEqual({ libraryId: 'lib-m', query: 'amelie', page: '1', pageSize: '50' }); });
  });

  it('opens the detail page on a row click but not on the fix match button', async () => {
    const harness = renderPage({ handler: contentApi([row()]) });
    const table = await screen.findByRole('table', { name: 'Content' });
    fireEvent.click(within(table).getByRole('button', { name: 'Fix match for Alpha (1999)' }));
    expect(await screen.findByRole('dialog', { name: 'Fix match: Alpha (1999)' })).toBeDefined();
    expect(harness.location().pathname).toBe('/admin/content');
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    await waitFor(() => { expect(screen.queryByRole('dialog')).toBeNull(); });

    fireEvent.click(within(table).getByText('Matched'));
    expect(await screen.findByText('Item page i1')).toBeDefined();
  });

  it('matches by ID when TMDB is unavailable, reloads the rows and shows the refresh job', async () => {
    const harness = renderPage({
      handler: contentApi([row({ matchState: 'unmatched', catalogueId: null })], 1, (call) => {
        if (call.path === '/api/v1/items/i1/match/candidates') return problem(503, 'metadata.provider_unavailable');
        if (call.path === '/api/v1/items/i1/match' && call.method === 'POST') return json({ jobId: 'job-1', deduplicated: false }, 202);
        return undefined;
      }),
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Fix match for Alpha (1999)' }));
    const dialog = await screen.findByRole('dialog', { name: 'Fix match: Alpha (1999)' });
    const form = await within(dialog).findByRole('form', { name: 'Match by ID' });
    fireEvent.change(within(form).getByLabelText('ID', { exact: true }), { target: { value: ' 603 ' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Apply ID' }));

    expect(await screen.findByText('Alpha (1999) matched, the metadata is being refreshed.')).toBeDefined();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(harness.calls.filter((c) => c.method === 'POST').map((c) => c.body)).toEqual([{ provider: 'tmdb', value: '603' }]);
    await waitFor(() => { expect(contentCalls(harness.calls)).toHaveLength(2); });
  });

  it('reloads on an item event and tells when every title is matched', async () => {
    const harness = renderPage({ path: '/admin/content?unmatched=1', handler: contentApi([]) });
    expect(await screen.findByText('All titles of this library are matched.')).toBeDefined();
    harness.emit('item', { itemId: 'i1', libraryId: 'lib-m' });
    await waitFor(() => { expect(contentCalls(harness.calls)).toHaveLength(2); });
  });

  it('without a movie or show library there is nothing to pick and no content query', async () => {
    const harness = renderPage({ handler: (call) => (call.path === '/api/v1/libraries' ? json([libraries[0]]) : undefined) });
    expect(await screen.findByText('No libraries yet.')).toBeDefined();
    expect(screen.queryByLabelText('Library')).toBeNull();
    expect(contentCalls(harness.calls)).toEqual([]);
  });
});

function renderButton(item: Partial<ItemDetail> | undefined, role: 'admin' | 'user') {
  const calls: string[] = [];
  const fetch = (request: Request) => {
    calls.push(new URL(request.url).pathname);
    return Promise.resolve(problem(503, 'metadata.provider_unavailable'));
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role, deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const full = item === undefined ? undefined : ({ id: 'i9', title: 'Matrix', year: 1999, kind: 'movie', ...item } as ItemDetail);
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <FixMatchButton {...(full === undefined ? {} : { item: full })} title={{ kind: full?.kind ?? 'movie', catalogueId: 'tmdb:603' }} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return calls;
}

describe('fix match on the detail page', () => {
  it('opens the dialog for an admin on a library movie or show', async () => {
    const calls = renderButton({ kind: 'show' }, 'admin');
    const button = screen.getByRole('button', { name: 'Fix match for Matrix (1999)' });
    expect(button.textContent).toBe('Fix match');
    fireEvent.click(button);
    expect(await screen.findByRole('dialog', { name: 'Fix match: Matrix (1999)' })).toBeDefined();
    await waitFor(() => { expect(calls).toContain('/api/v1/items/i9/match/candidates'); });
  });

  it('is hidden for users, seasons, episodes and Discover titles', () => {
    renderButton({}, 'user');
    renderButton({ kind: 'season' }, 'admin');
    renderButton({ kind: 'episode' }, 'admin');
    renderButton(undefined, 'admin');
    expect(screen.queryByRole('button')).toBeNull();
  });
});
