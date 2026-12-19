import { QueryClient } from '@tanstack/react-query';
import i18next from 'i18next';
import { describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import type { AuthState } from '../auth/session';
import type { ServerEvent } from '../events/sse';
import { resources } from './index';
import { bindUserLanguage, parseUserLanguage } from './userLanguage';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

const signedIn: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };

async function harness(initial: AuthState, answers: { language: string | null; effectiveLanguage: string }[]) {
  const i18n = i18next.createInstance();
  await i18n.init({ resources, lng: 'en', fallbackLng: 'en', interpolation: { escapeValue: false } });
  let state = initial;
  const sessionListeners = new Set<() => void>();
  const session = {
    getState: () => state,
    subscribe: (listener: () => void) => {
      sessionListeners.add(listener);
      return () => sessionListeners.delete(listener);
    },
  };
  const eventListeners = new Set<(event: ServerEvent) => void>();
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      eventListeners.add(listener);
      return () => eventListeners.delete(listener);
    },
  };
  let gets = 0;
  const fetch = (request: Request) => {
    if (request.method !== 'GET' || new URL(request.url).pathname !== '/api/v1/users/me') return Promise.resolve(json({}, 501));
    const answer = answers[Math.min(gets, answers.length - 1)];
    gets += 1;
    return Promise.resolve(json({ id: 'u1', name: 'anna', role: 'user', ...answer }));
  };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = { lang: 'en' };
  const stop = bindUserLanguage({
    i18n,
    client,
    api: createApiClient({ baseUrl: 'http://test', fetch }),
    session,
    events,
    preferred: ['fr-FR', 'en-GB'],
    root,
  });
  return {
    i18n,
    client,
    root,
    stop,
    gets: () => gets,
    setSession(next: AuthState) {
      state = next;
      for (const listener of sessionListeners) listener();
    },
    send(type: string, data: string) {
      for (const listener of eventListeners) listener({ id: '1', type, data });
    },
  };
}

describe('bindUserLanguage (D162)', () => {
  it('switches to effectiveLanguage once /users/me answers for a session that is already signed in', async () => {
    const h = await harness(signedIn, [{ language: null, effectiveLanguage: 'de' }]);
    expect(h.i18n.language).toBe('en');
    await settle();
    expect(h.gets()).toBe(1);
    expect(h.i18n.language).toBe('de');
    expect(h.root.lang).toBe('de');
    expect(h.i18n.t('account.language.title')).toBe('Sprache');
  });

  it('loads /users/me on sign-in and goes back to the browser language on sign-out', async () => {
    const h = await harness({ status: 'loading' }, [{ language: 'de', effectiveLanguage: 'de' }]);
    h.setSession({ status: 'signedOut', revoked: false });
    await settle();
    expect(h.gets()).toBe(0);

    h.setSession(signedIn);
    await settle();
    expect(h.gets()).toBe(1);
    expect(h.i18n.language).toBe('de');
    expect(h.root.lang).toBe('de');

    h.setSession({ status: 'signedOut', revoked: false });
    expect(h.i18n.language).toBe('en');
    expect(h.root.lang).toBe('en');
  });

  it('follows a changed server language of an unset user on the next /users/me', async () => {
    const h = await harness(signedIn, [
      { language: null, effectiveLanguage: 'de' },
      { language: null, effectiveLanguage: 'en' },
    ]);
    await settle();
    expect(h.i18n.language).toBe('de');

    await h.client.refetchQueries({ queryKey: ['users', 'me'] });
    expect(h.i18n.language).toBe('en');
    expect(h.root.lang).toBe('en');
  });

  it('applies user-language events of other devices to /users/me and the UI, and ignores invalid ones', async () => {
    const h = await harness(signedIn, [{ language: null, effectiveLanguage: 'en' }]);
    await settle();

    h.send('user-language', JSON.stringify({ language: 'de', effectiveLanguage: 'de' }));
    expect(h.i18n.language).toBe('de');
    expect(h.client.getQueryData<{ language: string | null; effectiveLanguage: string }>(['users', 'me'])).toMatchObject({
      language: 'de',
      effectiveLanguage: 'de',
    });

    h.send('user-language', JSON.stringify({ language: 'fr', effectiveLanguage: 'fr' }));
    h.send('user-language', '{not json');
    h.send('home-carousel', JSON.stringify({ language: null, effectiveLanguage: 'en' }));
    expect(h.i18n.language).toBe('de');

    h.send('user-language', JSON.stringify({ language: null, effectiveLanguage: 'en' }));
    expect(h.i18n.language).toBe('en');
    expect(h.client.getQueryData<{ language: string | null }>(['users', 'me'])?.language).toBeNull();
  });

  it('stops listening after the returned unsubscribe', async () => {
    const h = await harness(signedIn, [{ language: null, effectiveLanguage: 'en' }]);
    await settle();
    h.stop();
    h.send('user-language', JSON.stringify({ language: 'de', effectiveLanguage: 'de' }));
    expect(h.i18n.language).toBe('en');
  });
});

describe('parseUserLanguage', () => {
  it.each([
    [{ language: 'de', effectiveLanguage: 'de' }, { language: 'de', effectiveLanguage: 'de' }],
    [{ language: null, effectiveLanguage: 'en' }, { language: null, effectiveLanguage: 'en' }],
    [{ language: 'fr', effectiveLanguage: 'en' }, null],
    [{ language: null, effectiveLanguage: 'de-DE' }, null],
    [{ language: 'de' }, null],
    [{ effectiveLanguage: 'de' }, null],
    [null, null],
    ['de', null],
  ])('%j -> %j', (input, expected) => {
    expect(parseUserLanguage(input)).toEqual(expected);
  });
});
