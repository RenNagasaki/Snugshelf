import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { useUsers } from './users';

afterEach(cleanup);

function UserNames() {
  const users = useUsers();
  return <p>{users.data?.map((u) => u.name).join(', ') ?? 'loading'}</p>;
}

describe('useUsers', () => {
  it('reloads the list each time a page opens, even within the app-wide 30 s staleTime', async () => {
    const lists = [[{ name: 'alice' }], [{ name: 'alice' }, { name: 'bob' }]];
    let calls = 0;
    const fetch = () => {
      const body = lists[Math.min(calls, lists.length - 1)];
      calls += 1;
      return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));
    };
    const services: AppServices = {
      baseUrl: '',
      session: {} as unknown as AuthSession,
      api: createApiClient({ baseUrl: 'http://test', fetch }),
      events: {} as unknown as EventHub,
    };
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: 30_000, retry: false } } });
    const page = () => (
      <ServicesProvider services={services}>
        <QueryClientProvider client={client}>
          <UserNames />
        </QueryClientProvider>
      </ServicesProvider>
    );

    const first = render(page());
    expect(await screen.findByText('alice')).toBeDefined();
    first.unmount();

    render(page());
    expect(await screen.findByText('alice, bob')).toBeDefined();
    expect(calls).toBe(2);
  });
});
