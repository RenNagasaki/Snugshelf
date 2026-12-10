import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminUnmatchedPage } from './metadata';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderPage(libraries: unknown[], requested: string[], nextCursor: string | null = null) {
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    requested.push(path);
    if (path === '/api/v1/libraries') return Promise.resolve(json(libraries));
    if (path.endsWith('/unmatched')) return Promise.resolve(json({ items: [], nextCursor }));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <AdminUnmatchedPage />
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

describe('unmatched library picker', () => {
  it('offers no clips library', async () => {
    const requested: string[] = [];
    renderPage(
      [
        { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
        { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
      ],
      requested,
    );
    const select = await screen.findByLabelText('Library');
    expect(within(select).getAllByRole('option').map((o) => o.textContent)).toEqual(['Movies']);
    await waitFor(() => { expect(requested).toContain('/api/v1/libraries/lib-m/unmatched'); });
    expect(requested).not.toContain('/api/v1/libraries/lib-c/unmatched');
  });

  it('with only a clips library there is nothing to pick', async () => {
    renderPage([{ id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null }], []);
    expect(await screen.findByText('No libraries yet.')).toBeDefined();
    expect(screen.queryByLabelText('Library')).toBeNull();
  });
});

describe('unmatched paging', () => {
  it('offers the next page as an icon button named "Load more"', async () => {
    renderPage([{ id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null }], [], 'c2');
    expect(look(await screen.findByRole('button', { name: 'Load more' }))).toEqual(['', iconPaths.chevronDown]);
  });
});
