import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import { NotificationPrefsSection } from './NotificationPrefsSection';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(cleanup);

const kinds = ['recommendation', 'request-available', 'episode-on-shelf', 'episode-aired', 'feed-entry', 'snugshelf.youtube:video'];
const switches = [{ kind: 'snugshelf.youtube:video', label: 'New YouTube videos', on: true }];
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderSection(off: string[], put: (off: string[]) => Response = (o) => json({ off: o, kinds, switches }), extra: Record<string, unknown> = {}) {
  const puts: string[][] = [];
  const fetch = async (request: Request) => {
    if (request.method === 'GET') return json({ off, kinds, switches, ...extra });
    const body = (await request.json()) as { off: string[] };
    puts.push(body.off);
    return put(body.off);
  };
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = { subscribe: (l: (event: ServerEvent) => void) => (listeners.add(l), () => listeners.delete(l)) } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <NotificationPrefsSection />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  const emit = (data: unknown) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type: 'notification-prefs', data: JSON.stringify(data) });
    });
  };
  return { puts, emit };
}

const state = () => screen.getAllByRole('switch').map((s) => [s.closest('label')?.querySelector('.switch-label')?.textContent, (s as HTMLInputElement).checked]);

describe('NotificationPrefsSection (D155)', () => {
  it('shows one switch per kind, off for the stored kinds', async () => {
    renderSection(['episode-aired']);

    await screen.findByRole('switch', { name: 'Newly aired episodes' });

    expect(state()).toEqual([
      ['Recommendations from others', true],
      ['Fulfilled requests', true],
      ['New episodes on the shelf', true],
      ['Newly aired episodes', false],
      ['New feed entries', true],
      ['New YouTube videos', true],
    ]);
  });

  it('sends the whole off list when a switch changes', async () => {
    const { puts } = renderSection(['episode-aired']);

    fireEvent.click(await screen.findByRole('switch', { name: 'Fulfilled requests' }));
    await waitFor(() => {
      expect(puts).toEqual([['episode-aired', 'request-available']]);
    });
    fireEvent.click(screen.getByRole('switch', { name: 'Newly aired episodes' }));

    await waitFor(() => {
      expect(puts[1]).toEqual(['request-available']);
    });
    expect(screen.getByRole<HTMLInputElement>('switch', { name: 'Newly aired episodes' }).checked).toBe(true);
  });

  it('a refused save shows the error and returns to the stored state', async () => {
    renderSection([], () => json({ code: 'request.invalid', title: 'Bad Request', status: 400 }, 400));

    fireEvent.click(await screen.findByRole('switch', { name: 'Fulfilled requests' }));

    expect((await screen.findByRole('alert')).textContent).toBe('The request is not valid.');
    await waitFor(() => {
      expect(screen.getByRole<HTMLInputElement>('switch', { name: 'Fulfilled requests' }).checked).toBe(true);
    });
  });

  it('follows a change from another device live', async () => {
    const { emit } = renderSection([]);
    await screen.findByRole('switch', { name: 'Recommendations from others' });

    emit({ userId: 'u1', off: ['recommendation', 'snugshelf.youtube:video'] });

    await waitFor(() => {
      expect(state().filter(([, on]) => on === false).map(([name]) => name)).toEqual(['Recommendations from others', 'New YouTube videos']);
    });
  });

  it('lists the addon kinds of kinds with the server label, a kind without one by its name', async () => {
    const addonKinds = [...kinds, 'org.example.books:new-book', 'org.example.books:due'];
    const addonSwitches = [
      ...kinds.map((kind) => ({ kind, label: `server ${kind}`, on: true })),
      { kind: 'org.example.books:new-book', label: 'New books on the shelf', on: false },
    ];
    const { puts } = renderSection(['org.example.books:new-book'], (o) => json({ off: o, kinds: addonKinds, switches: addonSwitches }), { kinds: addonKinds, switches: addonSwitches });

    await screen.findByRole('switch', { name: 'New books on the shelf' });
    expect(state()).toEqual([
      ['Recommendations from others', true],
      ['Fulfilled requests', true],
      ['New episodes on the shelf', true],
      ['Newly aired episodes', true],
      ['New feed entries', true],
      ['server snugshelf.youtube:video', true],
      ['New books on the shelf', false],
      ['org.example.books:due', true],
    ]);
    fireEvent.click(screen.getByRole('switch', { name: 'org.example.books:due' }));
    await waitFor(() => {
      expect(puts).toEqual([['org.example.books:new-book', 'org.example.books:due']]);
    });
  });
});
