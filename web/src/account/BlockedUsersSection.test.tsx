import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import type { BlockedUser } from '../social/api';
import { BlockedUsersSection } from './BlockedUsersSection';
import { ContactLine } from './ContactLine';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(cleanup);

const json = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

type Handler = (method: string, path: string) => Response | undefined;

function renderWith(node: ReactNode, handler: Handler) {
  const writes: string[] = [];
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method !== 'GET') writes.push(`${request.method} ${path}`);
    return Promise.resolve(handler(request.method, path) ?? json({ status: 404, code: 'request.not_found', title: 'x' }, 404));
  };
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = { subscribe: (l: (event: ServerEvent) => void) => (listeners.add(l), () => listeners.delete(l)) } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{node}</QueryClientProvider>
    </ServicesProvider>,
  );
  const emit = (type: string) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type, data: '{}' });
    });
  };
  return { writes, emit };
}

const blocked = (id: string, name: string): BlockedUser => ({ user: { id, name, avatarUrl: null }, createdAt: '2026-12-16T10:00:00Z' });

describe('BlockedUsersSection (VIEWS.md 8.2)', () => {
  it('lists the blocked users and unblocks one', async () => {
    let list = [blocked('anna', 'Anna'), blocked('ben', 'Ben')];
    const { writes } = renderWith(<BlockedUsersSection />, (method, path) => {
      if (method === 'GET' && path === '/api/v1/users/me/blocks') return json(list);
      if (method === 'DELETE' && path === '/api/v1/users/me/blocks/ben') {
        list = list.filter((b) => b.user.id !== 'ben');
        return json(null, 204);
      }
      return undefined;
    });

    const items = await screen.findAllByRole('listitem');
    expect(items.map((li) => within(li).getByText(/Anna|Ben/).textContent)).toEqual(['Anna', 'Ben']);
    fireEvent.click(screen.getByRole('button', { name: 'Unblock Ben' }));

    await waitFor(() => {
      expect(screen.queryByText('Ben')).toBeNull();
    });
    expect(screen.getByText('Anna')).toBeTruthy();
    expect(writes).toEqual(['DELETE /api/v1/users/me/blocks/ben']);
  });

  it('says so when nobody is blocked and follows user-blocks from other devices', async () => {
    let list: BlockedUser[] = [];
    const { emit } = renderWith(<BlockedUsersSection />, (method) => (method === 'GET' ? json(list) : undefined));

    expect(await screen.findByText('You have not blocked anyone.')).toBeTruthy();
    list = [blocked('cleo', 'Cleo')];
    emit('user-blocks');

    expect(await screen.findByRole('button', { name: 'Unblock Cleo' })).toBeTruthy();
    expect(screen.queryByText('You have not blocked anyone.')).toBeNull();
  });

  it('shows the error of a failed unblock', async () => {
    renderWith(<BlockedUsersSection />, (method) =>
      method === 'GET' ? json([blocked('anna', 'Anna')]) : json({ status: 429, code: 'request.rate_limited', title: 'x' }, 429),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Unblock Anna' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Too many requests at once. Wait a moment and try again.');
  });
});

describe('ContactLine (VIEWS.md 8.2)', () => {
  it('shows the admin contact', async () => {
    renderWith(<ContactLine />, (_method, path) => (path === '/api/v1/server/contact' ? json({ contact: 'admin@example.org' }) : undefined));
    expect((await screen.findByText('admin@example.org')).closest('p')?.textContent).toBe('Admin contact: admin@example.org');
  });

  it('shows nothing without a contact', async () => {
    let asked = false;
    const { writes } = renderWith(
      <>
        <h2>account</h2>
        <ContactLine />
      </>,
      (_method, path) => {
        asked = path === '/api/v1/server/contact';
        return json({ contact: null });
      },
    );
    await waitFor(() => {
      expect(asked).toBe(true);
    });
    expect(screen.queryByText(/Admin contact/)).toBeNull();
    expect(writes).toEqual([]);
  });
});
