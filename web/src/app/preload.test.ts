import { QueryClient } from '@tanstack/react-query';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { ApiClient } from '../api/client';
import type { AuthSession, AuthState } from '../auth/session';
import { preload, type LoaderContext } from './preload';

function context(status: AuthState['status']): LoaderContext {
  const state = (status === 'signedIn' ? { status, userId: 'u', role: 'user', deviceId: 'd' } : status === 'signedOut' ? { status, revoked: false } : { status }) as AuthState;
  const session = { getState: () => state } as unknown as AuthSession;
  return { queryClient: new QueryClient(), services: { session, api: {} as ApiClient } };
}

describe('preload (D128 Stufe 2)', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it('wartet auf schnelle Daten und lädt sie in den Cache', async () => {
    const ctx = context('signedIn');
    await preload(ctx, 'enter', (client) => client.query({ queryKey: ['x'], queryFn: () => Promise.resolve(42) }));
    expect(ctx.queryClient.getQueryData(['x'])).toBe(42);
  });

  it('gibt die Navigation nach der Wartezeit frei, auch wenn die Daten noch fehlen', async () => {
    vi.useFakeTimers();
    let released = false;
    const done = preload(context('signedIn'), 'enter', () => new Promise(() => undefined), 300).then(() => {
      released = true;
    });
    await vi.advanceTimersByTimeAsync(299);
    expect(released).toBe(false);
    await vi.advanceTimersByTimeAsync(1);
    await done;
    expect(released).toBe(true);
  });

  it('schluckt Fehler, die Seite zeigt sie über ihre eigene Abfrage', async () => {
    await expect(preload(context('signedIn'), 'enter', () => Promise.reject(new Error('404')))).resolves.toBeUndefined();
  });

  it.each(['signedOut', 'loading'] as const)('lädt nichts, wenn nicht angemeldet (%s)', async (status) => {
    const load = vi.fn(() => Promise.resolve());
    await preload(context(status), 'enter', load);
    expect(load).not.toHaveBeenCalled();
  });

  it('lädt nichts bei stay: nur Suchparameter geändert, die Seite hält ihre Daten', async () => {
    const load = vi.fn(() => Promise.resolve());
    await preload(context('signedIn'), 'stay', load);
    expect(load).not.toHaveBeenCalled();
  });

  it('lädt auch beim Überfahren eines Links (preload)', async () => {
    const load = vi.fn(() => Promise.resolve());
    await preload(context('signedIn'), 'preload', load);
    expect(load).toHaveBeenCalledOnce();
  });
});
