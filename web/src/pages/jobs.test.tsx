import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n, type SupportedLanguage } from '../i18n';
import type { JobView } from '../ui/jobs';
import { AdminJobsPage } from './jobs';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderPage(posts: unknown[], jobs: readonly JobView[] = []) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/jobs') return json(jobs);
    if (request.method === 'GET' && path === '/api/v1/libraries') {
      return json([{ id: 'lib-a', name: 'Movies', deletingAt: null }, { id: 'lib-b', name: 'Shows', deletingAt: null }, { id: 'lib-c', name: 'Gone', deletingAt: '2026-11-28T00:00:00Z' }]);
    }
    if (request.method === 'POST' && path === '/api/v1/jobs') {
      const body = JSON.parse(await request.text()) as { kind: string; libraryId: string | null };
      posts.push(body);
      const ids = body.libraryId === null && body.kind === 'scan' ? ['j1', 'j2'] : ['j1'];
      return json({ jobId: ids[0], jobIds: ids }, 202);
    }
    return json({}, 501);
  };
  const state: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const router = createRouter({ routeTree: createRootRoute({ component: AdminJobsPage }), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('Aufgaben von Hand starten (D127)', () => {
  it('starts a library job for every library or for the chosen one, other kinds without library', async () => {
    const posts: unknown[] = [];
    renderPage(posts);
    const kind = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Job to start' });
    expect(Array.from(kind.options).map((o) => o.value)).toContain('trickplay');
    expect(kind.value).toBe('scan');
    const library = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Library' });
    await screen.findByRole('option', { name: 'Shows' });
    expect(Array.from(library.options).map((o) => o.textContent)).toEqual(['All libraries', 'Movies', 'Shows']);

    fireEvent.click(screen.getByRole('button', { name: 'Start job' }));
    expect(await screen.findByText('Scan queued for 2 libraries.')).toBeDefined();

    fireEvent.change(kind, { target: { value: 'trickplay' } });
    expect(screen.getByText(/only missing previews/)).toBeDefined();
    fireEvent.change(library, { target: { value: 'lib-b' } });
    expect(screen.queryByText(/only missing previews/)).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Start job' }));
    expect(await screen.findByText('Build previews queued.')).toBeDefined();

    fireEvent.change(kind, { target: { value: 'housekeeping' } });
    expect(screen.queryByRole('combobox', { name: 'Library' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Start job' }));
    expect(await screen.findByText('Housekeeping queued.')).toBeDefined();

    expect(posts).toEqual([
      { kind: 'scan', libraryId: null },
      { kind: 'trickplay', libraryId: 'lib-b' },
      { kind: 'housekeeping', libraryId: null },
    ]);
  });
});

describe('Jobs of the addon snugshelf.tmdb', () => {
  const failed: JobView = {
    id: 'job-1', kind: 'snugshelf.tmdb:anime-mapping', state: 'failed', targetType: null, targetId: null, progress: null,
    createdAt: '2026-12-29T10:00:00Z', startedAt: '2026-12-29T10:00:01Z', finishedAt: '2026-12-29T10:00:02Z', error: 'snugshelf.tmdb.download_failed', result: null,
  };

  afterEach(async () => {
    await initI18n(['en']);
  });

  it.each<[SupportedLanguage, string, string]>([
    ['en', 'Refresh anime mappings', 'The anime mappings could not be downloaded. Existing ones are kept, the next try starts on its own.'],
    ['de', 'Anime-Zuordnungen aktualisieren', 'Die Anime-Zuordnungen ließen sich nicht herunterladen. Vorhandene bleiben erhalten, der nächste Versuch startet von selbst.'],
  ])('shows the label of the anime mapping and the text of its failure code (%s)', async (language, label, error) => {
    await initI18n([language]);
    renderPage([], [failed]);
    const row = (await screen.findByRole('rowheader', { name: label })).closest('tr');
    expect(row?.querySelector('.error')?.textContent).toBe(error);
  });

  it('shows the raw kind and code of an addon without texts', async () => {
    renderPage([], [{ ...failed, kind: 'org.example.books:reindex', error: 'org.example.books.shop_down' }]);
    const row = (await screen.findByRole('rowheader', { name: 'org.example.books:reindex' })).closest('tr');
    expect(row?.querySelector('.error')?.textContent).toBe('org.example.books.shop_down');
  });
});
