import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import type { AppearanceView } from '../ui/appearance';
import { AdminAppearancePage } from './appearance';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const stored: AppearanceView = { accent: 'lilac', mode: 'dark', corners: 'round', headings: 'expressive', serverName: null, homeHero: true, updatedAt: null };

interface Put {
  readonly body: unknown;
}

function renderPage(answer: (body: unknown) => Response = (body) => json({ ...(body as object), updatedAt: '2026-11-26T10:00:00Z' })) {
  const puts: Put[] = [];
  const fetch = async (request: Request) => {
    if (request.method === 'GET' && new URL(request.url).pathname === '/api/v1/appearance') return json(stored);
    if (request.method === 'PUT' && new URL(request.url).pathname === '/api/v1/appearance') {
      const body: unknown = JSON.parse(await request.text());
      puts.push({ body });
      return answer(body);
    }
    return json({ status: 501, code: 'request.not_implemented' }, 501);
  };
  const state: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({ component: AdminAppearancePage });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return puts;
}

const publish = () => screen.getByRole<HTMLButtonElement>('button', { name: 'Publish for all devices' });
const discard = () => screen.getByRole('button', { name: 'Discard' });

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
  delete document.documentElement.dataset.accent;
  delete document.documentElement.dataset.mode;
});

describe('AdminAppearancePage', () => {
  it('publishes the changed draft and applies it to the page', async () => {
    const puts = renderPage();
    await screen.findByRole('button', { name: 'Coral', pressed: false });
    expect(publish().disabled).toBe(true);

    fireEvent.click(screen.getByRole('button', { name: 'Coral' }));
    fireEvent.click(screen.getByRole('button', { name: 'Light' }));
    fireEvent.click(screen.getByRole('button', { name: 'Square' }));
    fireEvent.click(screen.getByRole('button', { name: 'Neutral' }));
    fireEvent.change(screen.getByLabelText('Display name of the server'), { target: { value: '  Kino  ' } });
    fireEvent.click(screen.getByLabelText('Large stage with a recommendation'));
    fireEvent.click(publish());

    await screen.findByText(/^Published\./);
    expect(puts).toEqual([{ body: { accent: 'coral', mode: 'light', corners: 'square', headings: 'neutral', serverName: 'Kino', homeHero: false } }]);
    expect(document.documentElement.dataset.accent).toBe('coral');
    expect(document.documentElement.dataset.mode).toBe('light');
    expect(JSON.parse(localStorage.getItem('snugshelf-appearance') ?? 'null')).toMatchObject({ accent: 'coral', serverName: 'Kino' });
    expect(publish().disabled).toBe(true);
  });

  it('a preset sets all four values at once', async () => {
    const puts = renderPage();
    await screen.findByRole('button', { name: 'Daylight' });

    fireEvent.click(screen.getByRole('button', { name: 'Daylight' }));
    fireEvent.click(publish());

    await waitFor(() => {
      expect(puts).toHaveLength(1);
    });
    expect(puts[0]?.body).toEqual({ accent: 'sky', mode: 'light', corners: 'soft', headings: 'neutral', serverName: null, homeHero: true });
  });

  it('discard returns to the stored state without a request', async () => {
    const puts = renderPage();
    await screen.findByRole('button', { name: 'Mint' });

    fireEvent.click(screen.getByRole('button', { name: 'Mint' }));
    expect(screen.getByRole('button', { name: 'Mint' }).getAttribute('aria-pressed')).toBe('true');
    fireEvent.click(discard());

    expect(screen.getByRole('button', { name: 'Blue' }).getAttribute('aria-pressed')).toBe('true');
    expect(publish().disabled).toBe(true);
    expect(puts).toEqual([]);
  });

  it('a draft back at the stored values is not dirty', async () => {
    renderPage();
    await screen.findByRole('button', { name: 'Mint' });

    fireEvent.click(screen.getByRole('button', { name: 'Mint' }));
    fireEvent.click(screen.getByRole('button', { name: 'Blue' }));

    expect(publish().disabled).toBe(true);
  });

  it('shows the server error and keeps the draft', async () => {
    renderPage(() => json({ status: 400, code: 'request.invalid', title: 'Unknown accent.' }, 400));
    await screen.findByRole('button', { name: 'Honey' });

    fireEvent.click(screen.getByRole('button', { name: 'Honey' }));
    fireEvent.click(publish());

    await screen.findByRole('alert');
    expect(screen.getByRole('button', { name: 'Honey' }).getAttribute('aria-pressed')).toBe('true');
    expect(publish().disabled).toBe(false);
  });

  it('imports a file as a draft and rejects a foreign one', async () => {
    const puts = renderPage();
    await screen.findByRole('button', { name: 'Pink' });
    const input = screen.getByLabelText<HTMLInputElement>('Import', { selector: 'input' });
    const file = (text: string) => new File([text], 'design.json', { type: 'application/json' });

    fireEvent.change(input, { target: { files: [file('{"format":"other"}')] } });
    await screen.findByText('This file is not a Snugshelf design or comes from a newer version.');

    const design = { format: 'snugshelf-appearance', version: 1, accent: 'pink', mode: 'light', corners: 'soft', headings: 'neutral', serverName: 'Fremd', homeHero: false };
    fireEvent.change(input, { target: { files: [file(JSON.stringify(design))] } });

    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Pink' }).getAttribute('aria-pressed')).toBe('true');
    });
    expect(screen.queryByText('This file is not a Snugshelf design or comes from a newer version.')).toBeNull();
    expect(screen.getByLabelText<HTMLInputElement>('Display name of the server').value).toBe('Fremd');
    expect(puts).toEqual([]);
  });
});
