import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import type { ServerEvent } from '../events/sse';
import {
  bindHomeCarouselEvents,
  CarouselChoiceSaver,
  carouselSaverFor,
  choiceOf,
  parseCarouselChoice,
  shelfLibraries,
  toggleLibrary,
  type CarouselChoice,
} from './carouselChoice';
import { libraryTypesByName } from '../ui/testLibraryTypes';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

interface Pending {
  readonly body: CarouselChoice;
  readonly answer: (response: Response) => void;
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

function harness() {
  const puts: Pending[] = [];
  const fetch = async (request: Request) => {
    const body = (await request.json()) as CarouselChoice;
    return new Promise<Response>((answer) => {
      puts.push({ body, answer });
    });
  };
  const client = new QueryClient();
  client.setQueryData(['users', 'me'], { id: 'u1', name: 'Ada', homeCarousel: { mode: 'newest', libraryIds: [] } });
  client.setQueryData(['items', 'home'], { hubs: [] });
  client.setQueryData(['libraries'], []);
  const saver = new CarouselChoiceSaver(client, createApiClient({ baseUrl: 'http://test', fetch }));
  const me = () => client.getQueryData<{ homeCarousel: CarouselChoice }>(['users', 'me'])?.homeCarousel;
  const stale = (key: readonly unknown[]) => client.getQueryState(key)?.isInvalidated;
  return { puts, client, saver, me, stale };
}

describe('CarouselChoiceSaver', () => {
  it('sends at once, shows the choice while saving and takes the answer into /users/me, then refetches home', async () => {
    const { puts, saver, me, stale } = harness();
    saver.set({ mode: 'random', libraryIds: ['a'] });
    await settle();
    expect(puts.map((p) => p.body)).toEqual([{ mode: 'random', libraryIds: ['a'] }]);
    expect(saver.getSnapshot().local).toEqual({ mode: 'random', libraryIds: ['a'] });
    expect(saver.busy).toBe(true);
    expect(stale(['items', 'home'])).toBe(false);

    puts[0]?.answer(json({ mode: 'random', libraryIds: ['a'] }));
    await settle();
    expect(saver.getSnapshot()).toEqual({ local: null, error: null });
    expect(me()).toEqual({ mode: 'random', libraryIds: ['a'] });
    expect(stale(['items', 'home'])).toBe(true);
  });

  it('keeps one request in flight, sends only the latest choice after it and writes only the last answer', async () => {
    const { puts, saver, me, stale } = harness();
    saver.set({ mode: 'random', libraryIds: [] });
    saver.set({ mode: 'random', libraryIds: ['a'] });
    saver.set({ mode: 'random', libraryIds: ['a', 'b'] });
    await settle();
    expect(puts).toHaveLength(1);

    puts[0]?.answer(json({ mode: 'random', libraryIds: [] }));
    await settle();
    expect(puts.map((p) => p.body)).toEqual([
      { mode: 'random', libraryIds: [] },
      { mode: 'random', libraryIds: ['a', 'b'] },
    ]);
    expect(me()).toEqual({ mode: 'newest', libraryIds: [] });
    expect(saver.getSnapshot().local).toEqual({ mode: 'random', libraryIds: ['a', 'b'] });
    expect(stale(['items', 'home'])).toBe(false);

    puts[1]?.answer(json({ mode: 'random', libraryIds: ['a', 'b'] }));
    await settle();
    expect(puts).toHaveLength(2);
    expect(me()).toEqual({ mode: 'random', libraryIds: ['a', 'b'] });
    expect(stale(['items', 'home'])).toBe(true);
  });

  it('a rejected choice keeps the stored one, shows the error and refetches /users/me and the libraries', async () => {
    const { puts, saver, me, stale } = harness();
    saver.set({ mode: 'random', libraryIds: ['gone'] });
    await settle();
    puts[0]?.answer(json({ code: 'request.invalid', status: 400, title: 'bad' }, 400));
    await settle();
    expect(saver.getSnapshot().local).toBeNull();
    expect(saver.getSnapshot().error).toMatchObject({ problem: { code: 'request.invalid', status: 400 } });
    expect(me()).toEqual({ mode: 'newest', libraryIds: [] });
    expect(stale(['users', 'me'])).toBe(true);
    expect(stale(['libraries'])).toBe(true);
    expect(stale(['items', 'home'])).toBe(false);

    saver.set({ mode: 'newest', libraryIds: [] });
    expect(saver.getSnapshot().error).toBeNull();
  });
});

describe('bindHomeCarouselEvents', () => {
  function events() {
    let listener: (event: ServerEvent) => void = () => undefined;
    return {
      hub: { subscribe: (l: (event: ServerEvent) => void) => ((listener = l), () => undefined) },
      send: (data: unknown) => {
        listener({ id: '1', type: 'home-carousel', data: typeof data === 'string' ? data : JSON.stringify(data) });
      },
    };
  }

  function seeded() {
    const client = new QueryClient();
    client.setQueryData(['users', 'me'], { id: 'u1', homeCarousel: { mode: 'newest', libraryIds: [] } });
    client.setQueryData(['items', 'home'], { hubs: [] });
    const me = () => client.getQueryData<{ homeCarousel: CarouselChoice }>(['users', 'me'])?.homeCarousel;
    const homeStale = () => client.getQueryState(['items', 'home'])?.isInvalidated;
    return { client, me, homeStale };
  }

  it('writes the choice of another device into /users/me and refetches home', () => {
    const { client, me, homeStale } = seeded();
    const { hub, send } = events();
    bindHomeCarouselEvents(hub, client);
    send({ mode: 'random', libraryIds: ['a'] });
    expect(me()).toEqual({ mode: 'random', libraryIds: ['a'] });
    expect(homeStale()).toBe(true);
  });

  it('leaves home alone when the event repeats the choice this tab already has', () => {
    const { client, homeStale } = seeded();
    const { hub, send } = events();
    bindHomeCarouselEvents(hub, client);
    send({ mode: 'newest', libraryIds: [] });
    expect(homeStale()).toBe(false);
  });

  it('ignores events while an own save is in flight, and malformed data', async () => {
    const { client, me, homeStale } = seeded();
    const saver = carouselSaverFor(client, createApiClient({ baseUrl: 'http://test', fetch: () => new Promise<Response>(() => undefined) }));
    const { hub, send } = events();
    bindHomeCarouselEvents(hub, client);
    saver.set({ mode: 'random', libraryIds: ['mine'] });
    send({ mode: 'random', libraryIds: ['other'] });
    expect(me()).toEqual({ mode: 'newest', libraryIds: [] });
    expect(saver.getSnapshot().local).toEqual({ mode: 'random', libraryIds: ['mine'] });

    const fresh = seeded();
    const second = events();
    bindHomeCarouselEvents(second.hub, fresh.client);
    second.send('{nope');
    second.send({ mode: 'random', libraryIds: 'a' });
    second.send({ libraryIds: [] });
    expect(fresh.me()).toEqual({ mode: 'newest', libraryIds: [] });
    expect(fresh.homeStale()).toBe(false);
    expect(homeStale()).toBe(false);
    await settle();
  });
});

describe('choice helpers', () => {
  it('a me without homeCarousel, with null or an unknown mode reads as the default or newest', () => {
    expect(choiceOf(undefined)).toEqual({ mode: 'newest', libraryIds: [] });
    expect(choiceOf({})).toEqual({ mode: 'newest', libraryIds: [] });
    expect(choiceOf({ homeCarousel: null })).toEqual({ mode: 'newest', libraryIds: [] });
    expect(choiceOf({ homeCarousel: { mode: 'shuffle', libraryIds: ['a'] } })).toEqual({ mode: 'newest', libraryIds: ['a'] });
    expect(choiceOf({ homeCarousel: { mode: 'random', libraryIds: ['a'] } })).toEqual({ mode: 'random', libraryIds: ['a'] });
    expect(parseCarouselChoice({ mode: 'random', libraryIds: [1] })).toBeNull();
  });

  it('toggles one library and drops ids that are no longer selectable', () => {
    const choice: CarouselChoice = { mode: 'random', libraryIds: ['a', 'gone'] };
    expect(toggleLibrary(choice, 'b', true, ['a', 'b'])).toEqual({ mode: 'random', libraryIds: ['a', 'b'] });
    expect(toggleLibrary(choice, 'a', false, ['a', 'b'])).toEqual({ mode: 'random', libraryIds: [] });
    expect(toggleLibrary({ mode: 'random', libraryIds: ['a'] }, 'a', true, ['a'])).toEqual({ mode: 'random', libraryIds: ['a'] });
  });

  it('offers only libraries that are not being deleted and of a browsable type (no clips, no addon type)', () => {
    const lib = (id: string, type: string, deletingAt: string | null = null) => ({ id, type, deletingAt }) as Parameters<typeof shelfLibraries>[0][number];
    const all = [lib('m', 'movies'), lib('s', 'shows'), lib('c', 'clips'), lib('b', 'books'), lib('d', 'movies', '2026-12-10T00:00:00Z')];
    expect(shelfLibraries(all, libraryTypesByName()).map((l) => l.id)).toEqual(['m', 's']);
    expect(shelfLibraries(all, undefined)).toEqual([]);
  });
});
