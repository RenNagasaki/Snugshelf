import { describe, expect, it } from 'vitest';
import { AuthSession, type AuthTokens } from './session';
import { MemoryStore } from './storage';

const future = new Date(Date.now() + 15 * 60_000).toISOString();

function tokens(n: number, role = 'admin'): AuthTokens {
  return {
    accessToken: `access-${String(n)}`,
    accessTokenExpiresAt: future,
    refreshToken: `refresh-${String(n)}`,
    refreshTokenExpiresAt: future,
    userId: 'u1',
    deviceId: 'd1',
    role,
  };
}

function problem(status: number, code: string): Response {
  return Response.json({ status, code }, { status, headers: { 'Content-Type': 'application/problem+json' } });
}

/** Kleiner Fake-Server: gültige Refresh-Tokens rotieren, gültige Access-Tokens dürfen /users/me. */
class FakeServer {
  next = 1;
  validRefresh = new Set<string>();
  validAccess = new Set<string>();
  refreshCalls: string[] = [];
  loginBodies: unknown[] = [];

  issue(): AuthTokens {
    const t = tokens(this.next++);
    this.validRefresh.add(t.refreshToken);
    this.validAccess.add(t.accessToken);
    return t;
  }

  fetch = async (request: Request): Promise<Response> => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/auth/login') {
      this.loginBodies.push(await request.json());
      return Response.json(this.issue());
    }
    if (path === '/api/v1/auth/refresh') {
      const { refreshToken } = (await request.json()) as { refreshToken: string };
      this.refreshCalls.push(refreshToken);
      if (!this.validRefresh.delete(refreshToken)) return problem(401, 'auth.refresh_revoked');
      return Response.json(this.issue());
    }
    const auth = request.headers.get('Authorization')?.replace('Bearer ', '') ?? '';
    if (!this.validAccess.has(auth)) return problem(401, 'auth.token_revoked');
    return Response.json({ ok: true });
  };

  /** Passwortwechsel: neue Generation, alles bisherige ungültig, ein neues Paar für das aufrufende Device. */
  changePassword(): AuthTokens {
    this.validAccess.clear();
    this.validRefresh.clear();
    return this.issue();
  }
}

function session(server: FakeServer, store: MemoryStore) {
  return new AuthSession({ baseUrl: 'http://server.test', store, fetch: server.fetch, lock: (_name, fn) => fn() });
}

const me = () => new Request('http://server.test/api/v1/users/me');

describe('AuthSession', () => {
  it('meldet an, speichert Refresh-Token und deviceId und schickt die deviceId beim nächsten Login mit', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const a = session(server, store);

    await a.login('admin', 'pw');
    await a.login('admin', 'pw');

    expect(a.getState()).toMatchObject({ status: 'signedIn', role: 'admin', deviceId: 'd1' });
    expect(await store.get('refreshToken')).toBe('refresh-2');
    expect(server.loginBodies[0]).toMatchObject({ deviceId: null, platform: 'web' });
    expect(server.loginBodies[1]).toMatchObject({ deviceId: 'd1' });
  });

  it('startet mit dem gespeicherten Refresh-Token angemeldet, ohne Token abgemeldet', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const empty = session(server, new MemoryStore());
    await empty.init();
    expect(empty.getState()).toEqual({ status: 'signedOut', revoked: false });

    await store.set('refreshToken', server.issue().refreshToken);
    const a = session(server, store);
    await a.init();
    expect(a.getState().status).toBe('signedIn');
  });

  it('Passwortwechsel in Tab A: Tab B liest das neue Refresh-Token nach und bleibt angemeldet (§7)', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const tabA = session(server, store);
    const tabB = session(server, store);
    await tabA.login('admin', 'pw');
    await tabB.init();

    await tabA.adopt(server.changePassword());
    const response = await tabB.fetch(me());

    expect(response.status).toBe(200);
    expect(tabB.getState().status).toBe('signedIn');
    expect((await tabA.fetch(me())).status).toBe(200);
  });

  it('nach auth.refresh_revoked abgemeldet und das Token gelöscht', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const a = session(server, store);
    await a.login('admin', 'pw');

    server.validAccess.clear();
    server.validRefresh.clear();
    const response = await a.fetch(me());

    expect(response.status).toBe(401);
    expect(a.getState()).toEqual({ status: 'signedOut', revoked: true });
    expect(await store.get('refreshToken')).toBeUndefined();
  });

  it('parallele 401 lösen nur einen Refresh aus', async () => {
    const server = new FakeServer();
    const a = session(server, new MemoryStore());
    await a.login('admin', 'pw');
    server.validAccess.clear();

    const results = await Promise.all([a.fetch(me()), a.fetch(me()), a.fetch(me())]);

    expect(results.map((r) => r.status)).toEqual([200, 200, 200]);
    expect(server.refreshCalls).toHaveLength(1);
  });

  it('ohne Web Lock: hat ein anderer Tab das Token währenddessen rotiert, nimmt der Refresh das neue', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const a = session(server, store);
    await a.login('admin', 'pw');
    // Ein anderer Tab rotiert, nachdem a das Token gelesen hat: a bekommt 401 und findet das neue Token.
    const original = server.fetch;
    let first = true;
    server.fetch = async (request) => {
      if (first && new URL(request.url).pathname === '/api/v1/auth/refresh') {
        first = false;
        const other = server.issue();
        server.validRefresh.clear();
        server.validRefresh.add(other.refreshToken);
        await store.set('refreshToken', other.refreshToken);
        return problem(401, 'auth.refresh_revoked');
      }
      return original(request);
    };
    const b = new AuthSession({ baseUrl: 'http://server.test', store, fetch: (r) => server.fetch(r), lock: (_n, fn) => fn() });

    expect(await b.refresh()).toBe(true);
    expect(b.getState().status).toBe('signedIn');
  });

  it('Abmelden meldet die anderen Tabs per Nachricht ab', async () => {
    const server = new FakeServer();
    const store = new MemoryStore();
    const channelA = new BroadcastChannel('test-auth');
    const channelB = new BroadcastChannel('test-auth');
    const a = new AuthSession({ baseUrl: 'http://server.test', store, fetch: server.fetch, channel: channelA, lock: (_n, fn) => fn() });
    const b = new AuthSession({ baseUrl: 'http://server.test', store, fetch: server.fetch, channel: channelB, lock: (_n, fn) => fn() });
    await a.login('admin', 'pw');
    await b.init();

    const signedOut = new Promise<void>((resolve) => b.subscribe(() => { if (b.getState().status === 'signedOut') resolve(); }));
    await a.logout();
    await signedOut;

    expect(b.getState().status).toBe('signedOut');
    channelA.close();
    channelB.close();
  });
});
