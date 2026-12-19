import { QueryClient } from '@tanstack/react-query';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import type { ServerEvent } from '../../events/sse';
import { bindSidebarEvents, readRemembered, remember, saveDelayMs, saverFor, SidebarSaver } from './api';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

interface Pending {
  readonly order: readonly string[];
  readonly answer: (response: Response) => void;
}

function harness() {
  const puts: Pending[] = [];
  const fetch = async (request: Request) => {
    const body = (await request.json()) as { order: string[] };
    return new Promise<Response>((answer) => {
      puts.push({ order: body.order, answer });
    });
  };
  const client = new QueryClient();
  client.setQueryData(['users', 'me'], { id: 'u1', name: 'Ada', sidebarOrder: ['home'] });
  const storage = new Map<string, string>();
  const store = { setItem: (k: string, v: string) => storage.set(k, v), getItem: (k: string) => storage.get(k) ?? null };
  const saver = new SidebarSaver(client, createApiClient({ baseUrl: 'http://test', fetch }), 'u1', store);
  const me = () => client.getQueryData<{ sidebarOrder: string[] }>(['users', 'me'])?.sidebarOrder;
  return { puts, client, saver, me, store };
}

const settle = () => vi.advanceTimersByTimeAsync(0);

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
});

afterEach(() => {
  vi.useRealTimers();
  localStorage.clear();
});

describe('SidebarSaver', () => {
  it('sends a row of quick moves as one request with the final order', async () => {
    const { puts, saver, me } = harness();
    saver.set(['a', 'home']);
    saver.set(['home', 'a']);
    expect(saver.getSnapshot().local).toEqual(['home', 'a']);
    await vi.advanceTimersByTimeAsync(saveDelayMs - 1);
    expect(puts).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(1);
    expect(puts.map((p) => p.order)).toEqual([['home', 'a']]);

    puts[0]?.answer(json({ order: ['home', 'a'] }));
    await settle();
    expect(saver.getSnapshot()).toEqual({ local: null, error: null });
    expect(me()).toEqual(['home', 'a']);
  });

  it('keeps one request in flight and sends the latest order after it', async () => {
    const { puts, saver, me } = harness();
    saver.set(['x']);
    saver.flush();
    await settle();
    saver.set(['y']);
    saver.set(['z']);
    await vi.advanceTimersByTimeAsync(saveDelayMs);
    expect(puts.map((p) => p.order)).toEqual([['x']]);

    puts[0]?.answer(json({ order: ['x'] }));
    await settle();
    expect(puts.map((p) => p.order)).toEqual([['x'], ['z']]);
    expect(saver.getSnapshot().local).toEqual(['z']);
    expect(me()).toEqual(['home']);

    puts[1]?.answer(json({ order: ['z'] }));
    await settle();
    expect(puts).toHaveLength(2);
    expect(me()).toEqual(['z']);
  });

  it('flush sends at once', async () => {
    const { puts, saver } = harness();
    saver.set(['a']);
    saver.flush();
    await settle();
    expect(puts.map((p) => p.order)).toEqual([['a']]);
  });

  it('a rejected order shows the server order again with the error', async () => {
    const { puts, saver, me, store } = harness();
    saver.set(['a']);
    saver.flush();
    await settle();
    puts[0]?.answer(json({ code: 'request.invalid', title: 'bad' }, 400));
    await settle();
    expect(saver.getSnapshot().local).toBeNull();
    expect(saver.getSnapshot().error).not.toBeNull();
    expect(me()).toEqual(['home']);
    expect(readRemembered('u1', store)).toEqual({ order: ['home'], pending: false });
  });

  it('remembers a pending order until the server confirms it', async () => {
    const { puts, saver, store } = harness();
    saver.set(['a']);
    expect(readRemembered('u1', store)).toEqual({ order: ['a'], pending: true });
    saver.flush();
    await settle();
    puts[0]?.answer(json({ order: ['a'] }));
    await settle();
    expect(readRemembered('u1', store)).toEqual({ order: ['a'], pending: false });
  });
});

describe('bindSidebarEvents', () => {
  function events() {
    let listener: (event: ServerEvent) => void = () => undefined;
    return {
      hub: { subscribe: (l: (event: ServerEvent) => void) => ((listener = l), () => undefined) },
      send: (data: unknown) => {
        listener({ id: '1', type: 'sidebar-order', data: JSON.stringify(data) });
      },
    };
  }

  it('writes the order of another device into /users/me', () => {
    const client = new QueryClient();
    client.setQueryData(['users', 'me'], { id: 'u1', sidebarOrder: ['home'] });
    const { hub, send } = events();
    bindSidebarEvents(hub, client);
    send({ order: ['playlists', 'home'] });
    expect(client.getQueryData<{ sidebarOrder: string[] }>(['users', 'me'])?.sidebarOrder).toEqual(['playlists', 'home']);
  });

  it('leaves the order alone while an own save is pending, and ignores malformed data', async () => {
    const client = new QueryClient();
    client.setQueryData(['users', 'me'], { id: 'u1', sidebarOrder: ['home'] });
    const saver = saverFor(client, createApiClient({ baseUrl: 'http://test', fetch: () => new Promise<Response>(() => undefined) }), 'u1');
    const { hub, send } = events();
    bindSidebarEvents(hub, client);
    saver.set(['mine']);
    send({ order: ['other'] });
    send({ order: 'nope' });
    expect(client.getQueryData<{ sidebarOrder: string[] }>(['users', 'me'])?.sidebarOrder).toEqual(['home']);
    expect(saver.getSnapshot().local).toEqual(['mine']);
    await settle();
  });
});

describe('remembered order', () => {
  it('reads only a string list', () => {
    const storage = (value: string | null) => ({ getItem: () => value });
    expect(readRemembered('u1', storage(null))).toBeNull();
    expect(readRemembered('u1', storage('{nope'))).toBeNull();
    expect(readRemembered('u1', storage('{"order":[1]}'))).toBeNull();
    expect(readRemembered('u1', storage('{"order":["a"],"pending":true}'))).toEqual({ order: ['a'], pending: true });
    remember('u1', { order: ['b'], pending: false });
    expect(readRemembered('u1')).toEqual({ order: ['b'], pending: false });
  });
});
