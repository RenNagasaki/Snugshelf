import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it } from 'vitest';
import type { AuthState } from './session';
import { clearCacheOnSignOut } from './signOutCache';

function fakeSession(initial: AuthState) {
  let state = initial;
  const listeners = new Set<() => void>();
  return {
    getState: () => state,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    set(next: AuthState) {
      state = next;
      listeners.forEach((l) => { l(); });
    },
  };
}

const signedIn: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
const signedOut: AuthState = { status: 'signedOut', revoked: false };

describe('clearCacheOnSignOut', () => {
  it('keeps a query that is still running when the first start ends signed out', async () => {
    const session = fakeSession({ status: 'loading' });
    const client = new QueryClient();
    clearCacheOnSignOut(session, client);
    let release: (value: { presetName: string }) => void = () => undefined;
    const preview = client.query({ queryKey: ['auth', 'invite-preview', 'code'], queryFn: () => new Promise<{ presetName: string }>((r) => { release = r; }) });
    session.set(signedOut);
    release({ presetName: 'admin' });
    await preview;
    expect(client.getQueryData(['auth', 'invite-preview', 'code'])).toEqual({ presetName: 'admin' });
  });

  it('clears the cache when a signed-in user signs out', () => {
    const session = fakeSession(signedIn);
    const client = new QueryClient();
    clearCacheOnSignOut(session, client);
    client.setQueryData(['users', 'me'], { name: 'u1' });
    session.set(signedOut);
    expect(client.getQueryData(['users', 'me'])).toBeUndefined();
  });

  it('clears after a later sign-in and sign-out that followed a signed-out start', () => {
    const session = fakeSession({ status: 'loading' });
    const client = new QueryClient();
    clearCacheOnSignOut(session, client);
    session.set(signedOut);
    session.set(signedIn);
    client.setQueryData(['users', 'me'], { name: 'u1' });
    session.set({ status: 'signedOut', revoked: true });
    expect(client.getQueryData(['users', 'me'])).toBeUndefined();
  });
});
