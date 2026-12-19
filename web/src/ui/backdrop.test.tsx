import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { BrowseHomePage } from '../pages/browse';
import { Image } from './Image';
import { itemKeys, type ItemImage } from './items';
import {
  backdropCrossfadeMs,
  backdropKey,
  backdropLingerMs,
  forgetHomeBackdrop,
  homeBackdropStorageKey,
  PageBackdrop,
  PageBackdropHost,
  resetPageBackdropForTests,
} from './PageBackdrop';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } });

type Server = {
  backdropEnabled: boolean;
  ambientBackdropEnabled: boolean;
  ambientBackdrop: boolean;
  userId: string;
  hold: Promise<void> | null;
  holdMe: Promise<void> | null;
};
let server: Server;

function services(): AppServices {
  const fetch = async (request: Request) => {
    if (server.hold !== null) await server.hold;
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/users/me' && server.holdMe !== null) await server.holdMe;
    if (path === '/api/v1/playback/presentation')
      return json({
        backdropEnabled: server.backdropEnabled,
        ambientBackdropEnabled: server.ambientBackdropEnabled,
        themeMusicEnabled: false,
        themeVolume: 0,
        trailerEmbedEnabled: false,
      });
    if (path === '/api/v1/users/me') return json({ id: server.userId, name: 'anna', role: 'user', ambientBackdrop: server.ambientBackdrop });
    return json({}, 404);
  };
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
}

const svc = services();
let client: QueryClient;

const signedIn = (userId = 'u1'): AuthState => ({ status: 'signedIn', userId, role: 'user', deviceId: 'd1' });
const signedOut: AuthState = { status: 'signedOut', revoked: false };

function Shell({ children, auth = signedIn(), suppressed = false }: {
  readonly children?: ReactNode;
  readonly auth?: AuthState;
  readonly suppressed?: boolean;
}) {
  return (
    <ServicesProvider services={svc}>
      <QueryClientProvider client={client}>
        <PageBackdropHost auth={auth} suppressed={suppressed} />
        {children}
      </QueryClientProvider>
    </ServicesProvider>
  );
}

let seq = 0;
const image = (id: string): ItemImage => ({ id, kind: 'backdrop', url: `/api/v1/images/${id}?n=${String(++seq)}`, blurHash: 'LEHV6nWB2yk8pyo0adR*.7kCMdnj' });

async function settle(ms = 50) {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
}

const layers = () => [...document.querySelectorAll('.page-backdrop-layer')];
const sources = () => layers().map((l) => l.querySelector('img')?.getAttribute('src') ?? '');
/** Per layer (bottom to top): whether it shows image `id`. */
const shows = (id: string) => sources().map((src) => src.includes(`/images/${id}?`));
const load = (layer: Element | undefined) => {
  const img = layer?.querySelector('img');
  if (img != null) fireEvent.load(img);
};
const fail = (layer: Element | undefined) => {
  const img = layer?.querySelector('img');
  if (img != null) fireEvent.error(img);
};
const stored = () => {
  const raw = localStorage.getItem(homeBackdropStorageKey);
  return raw === null ? null : (JSON.parse(raw) as unknown);
};
const marked = () => document.documentElement.hasAttribute('data-backdrop');

beforeAll(async () => {
  await initI18n(['en']);
});

beforeEach(() => {
  vi.useFakeTimers();
  server = { backdropEnabled: true, ambientBackdropEnabled: true, ambientBackdrop: true, userId: 'u1', hold: null, holdMe: null };
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  localStorage.clear();
  resetPageBackdropForTests();
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
  localStorage.clear();
});

/** Home slide `a` registered, then the home page left: the remembered image stays painted. */
async function leaveHome(a: ItemImage) {
  const view = render(
    <Shell>
      <PageBackdrop image={a} kind="home" />
    </Shell>,
  );
  await settle();
  load(layers()[0]);
  view.rerender(<Shell />);
  await settle(backdropLingerMs * 2);
  return view;
}

describe('Image aus dem Cache (D128 Stufe 4)', () => {
  it('ein schon geladenes Bild erscheint beim nächsten Mount ohne BlurHash und ohne Einblenden', () => {
    const poster = { ...image('p'), kind: 'poster' } as ItemImage;
    const first = render(
      <ServicesProvider services={svc}>
        <Image image={poster} alt="" />
      </ServicesProvider>,
    );
    expect(first.container.querySelector('canvas.media-blur')).not.toBeNull();
    const img = first.container.querySelector('img');
    expect(img?.className).toBe('media-img');
    if (img !== null) fireEvent.load(img);
    expect(first.container.querySelector('img')?.className).toBe('media-img media-loaded');
    first.unmount();

    const again = render(
      <ServicesProvider services={svc}>
        <Image image={poster} alt="" />
      </ServicesProvider>,
    );
    expect(again.container.querySelector('canvas.media-blur')).toBeNull();
    expect(again.container.querySelector('img')?.className).toBe('media-img media-loaded media-instant');
  });

  it('reports a failed load', () => {
    const onError = vi.fn();
    const view = render(
      <ServicesProvider services={svc}>
        <Image image={image('broken')} alt="" onError={onError} />
      </ServicesProvider>,
    );
    fail(view.container);
    expect(onError).toHaveBeenCalledTimes(1);
  });
});

describe('PageBackdrop (D128 Stufe 4)', () => {
  it('das erste Bild steht ohne Überblenden', async () => {
    render(
      <Shell>
        <PageBackdrop image={image('a')} />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(1);
    expect(layers()[0]?.classList.contains('page-backdrop-fade')).toBe(false);
  });

  it('ein neues Bild blendet über das alte, danach bleibt nur das neue', async () => {
    const a = image('a');
    const { rerender } = render(
      <Shell>
        <PageBackdrop key="1" image={a} />
      </Shell>,
    );
    await settle();
    rerender(
      <Shell>
        <PageBackdrop key="2" image={image('b')} />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(2);
    const top = layers()[1];
    expect(top?.classList.contains('page-backdrop-fade')).toBe(true);
    expect(top?.classList.contains('page-backdrop-ready')).toBe(false);

    // Das alte bleibt, solange das neue Bild noch lädt.
    await settle(backdropCrossfadeMs * 2);
    expect(layers()).toHaveLength(2);

    load(top);
    await settle(0);
    expect(layers()[1]?.classList.contains('page-backdrop-ready')).toBe(true);
    await settle(backdropCrossfadeMs - 10);
    expect(layers()).toHaveLength(2);
    await settle(20);
    expect(layers()).toHaveLength(1);
    expect(layers()[0]?.querySelector('img')?.getAttribute('src')).toContain('/images/b');
  });

  it('dasselbe Bild auf der nächsten Seite bleibt stehen, ohne Animation', async () => {
    const { rerender } = render(
      <Shell>
        <PageBackdrop key="1" image={image('a')} />
      </Shell>,
    );
    await settle();
    const before = layers()[0];
    rerender(
      <Shell>
        <PageBackdrop key="2" image={image('a')} />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(1);
    expect(layers()[0]).toBe(before);
    expect(layers()[0]?.classList.contains('page-backdrop-fade')).toBe(false);
  });

  it('a plain URL is drawn as it is, without srcset or a width', async () => {
    render(
      <Shell>
        <PageBackdrop image="api/v1/images/tmdb/w1280/back.jpg?st=one" />
      </Shell>,
    );
    await settle();
    const img = layers()[0]?.querySelector('img');
    expect(img?.getAttribute('src')).toBe('/base/api/v1/images/tmdb/w1280/back.jpg?st=one');
    expect(img?.hasAttribute('srcset')).toBe(false);
  });

  it('the same URL with a new st token stays without animation, another URL cross-fades', async () => {
    const { rerender } = render(
      <Shell>
        <PageBackdrop key="1" image="api/v1/images/tmdb/w1280/back.jpg?st=one" />
      </Shell>,
    );
    await settle();
    const before = layers()[0];
    rerender(
      <Shell>
        <PageBackdrop key="2" image="api/v1/images/tmdb/w1280/back.jpg?st=two" />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(1);
    expect(layers()[0]).toBe(before);
    expect(layers()[0]?.querySelector('img')?.getAttribute('src')).toBe('/base/api/v1/images/tmdb/w1280/back.jpg?st=two');

    rerender(
      <Shell>
        <PageBackdrop key="3" image="api/v1/images/tmdb/w1280/other.jpg?st=three" />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(2);
    const top = layers()[1];
    expect(top?.classList.contains('page-backdrop-fade')).toBe(true);
    load(top);
    await settle(backdropCrossfadeMs + 10);
    expect(layers()).toHaveLength(1);
    expect(layers()[0]?.querySelector('img')?.getAttribute('src')).toBe('/base/api/v1/images/tmdb/w1280/other.jpg?st=three');
  });

  it('backdropKey drops only the st signature of a URL', () => {
    expect(backdropKey('api/v1/images/tmdb/w1280/a.jpg?st=x&w=2')).toBe('url:/api/v1/images/tmdb/w1280/a.jpg?w=2');
    expect(backdropKey('api/v1/images/tmdb/w1280/a.jpg?st=y&w=2')).toBe(backdropKey('api/v1/images/tmdb/w1280/a.jpg?st=x&w=2'));
    expect(backdropKey(image('a'))).toBe('a');
  });

  it('ohne Anmeldung bleibt das Bild kurz stehen und verschwindet dann', async () => {
    const { rerender } = render(
      <Shell>
        <PageBackdrop image={image('a')} />
      </Shell>,
    );
    await settle();
    rerender(<Shell />);
    await settle(backdropLingerMs - 100);
    expect(layers()).toHaveLength(1);
    await settle(200);
    expect(layers()).toHaveLength(0);
  });

  it('a failed URL layer is dropped and the layer below stays visible', async () => {
    const { rerender } = render(
      <Shell>
        <PageBackdrop key="1" image="api/v1/images/tmdb/w1280/one.jpg?st=a" />
      </Shell>,
    );
    await settle();
    load(layers()[0]);
    rerender(
      <Shell>
        <PageBackdrop key="2" image="api/v1/images/tmdb/w1280/two.jpg?st=b" />
      </Shell>,
    );
    await settle();
    expect(layers()).toHaveLength(2);
    fail(layers()[1]);
    await settle(backdropCrossfadeMs * 2);
    expect(sources()).toEqual(['/base/api/v1/images/tmdb/w1280/one.jpg?st=a']);
    expect(layers()[0]?.classList.contains('page-backdrop-fade')).toBe(false);
  });
});

describe('app-wide backdrop (D151)', () => {
  it('keeps the home image after the home page is left and stores it for this user', async () => {
    const a = image('a');
    await leaveHome(a);
    expect(shows('a')).toEqual([true]);
    expect(stored()).toEqual({ userId: 'u1', image: a });
    expect(marked()).toBe(true);
  });

  it('a page registration wins and the home image comes back after the linger time', async () => {
    const a = image('a');
    const view = await leaveHome(a);
    view.rerender(
      <Shell>
        <PageBackdrop image={image('b')} />
      </Shell>,
    );
    await settle();
    load(layers()[1]);
    await settle(backdropCrossfadeMs + 10);
    expect(shows('b')).toEqual([true]);
    expect(stored()).toEqual({ userId: 'u1', image: a });

    view.rerender(<Shell />);
    await settle(backdropLingerMs - 100);
    expect(shows('b')).toEqual([true]);
    await settle(200);
    expect(shows('a')).toEqual([false, true]);
    expect(layers()[1]?.classList.contains('page-backdrop-fade')).toBe(true);
    load(layers()[1]);
    await settle(backdropCrossfadeMs + 10);
    expect(shows('a')).toEqual([true]);
  });

  it('a registration without kind counts as a page and is not remembered', async () => {
    const { rerender } = render(
      <Shell>
        <PageBackdrop image={image('p')} />
      </Shell>,
    );
    await settle();
    rerender(<Shell />);
    await settle(backdropLingerMs + 100);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
  });

  it('a slide without image keeps the previously remembered one', async () => {
    const a = image('a');
    const view = await leaveHome(a);
    view.rerender(
      <Shell>
        <PageBackdrop image={null} kind="home" />
      </Shell>,
    );
    await settle(backdropLingerMs * 2);
    expect(shows('a')).toEqual([true]);
    expect(stored()).toEqual({ userId: 'u1', image: a });
  });

  it.each([
    ['the server switch', { ambientBackdropEnabled: false }],
    ['the own preference', { ambientBackdrop: false }],
  ])('with %s off the home image clears after the linger time and the stored entry goes', async (_name, off) => {
    Object.assign(server, off);
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: image('old') }));
    const { rerender } = render(
      <Shell>
        <PageBackdrop image={image('a')} kind="home" />
      </Shell>,
    );
    await settle();
    expect(shows('a')).toEqual([true]);
    expect(stored()).toBeNull();
    rerender(<Shell />);
    await settle(backdropLingerMs - 100);
    expect(shows('a')).toEqual([true]);
    await settle(200);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
    expect(marked()).toBe(false);
  });

  it('with the master switch off nothing is painted, marked or stored, also on a detail page', async () => {
    server.backdropEnabled = false;
    const { rerender } = render(
      <Shell>
        <PageBackdrop image={image('a')} kind="home" />
      </Shell>,
    );
    await settle();
    expect(document.querySelector('.page-backdrop')).toBeNull();
    expect(stored()).toBeNull();
    rerender(
      <Shell>
        <PageBackdrop image={image('d')} />
      </Shell>,
    );
    await settle();
    expect(document.querySelector('.page-backdrop')).toBeNull();
    expect(marked()).toBe(false);
  });

  it('on a cold start paints the stored image of this user only once presentation and me are loaded', async () => {
    const a = image('a');
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: a }));
    let open: () => void = () => undefined;
    server.hold = new Promise<void>((resolve) => {
      open = resolve;
    });
    render(<Shell />);
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
    expect(marked()).toBe(false);
    open();
    await settle();
    expect(shows('a')).toEqual([true]);
    expect(marked()).toBe(true);
  });

  it.each([
    [true, [true]],
    [false, []],
  ])('on a cold start with presentation loaded waits for me (own preference %s)', async (preference, painted) => {
    const a = image('a');
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: a }));
    server.ambientBackdrop = preference;
    let open: () => void = () => undefined;
    server.holdMe = new Promise<void>((resolve) => {
      open = resolve;
    });
    render(<Shell />);
    await settle(backdropLingerMs * 2);
    expect(client.getQueryState(['playback', 'presentation'])?.status).toBe('success');
    expect(layers()).toHaveLength(0);
    open();
    await settle(backdropLingerMs * 2);
    expect(shows('a')).toEqual(painted);
    expect(stored()).toEqual(preference ? { userId: 'u1', image: a } : null);
  });

  it('on a cold start does not paint the entry of another user and deletes it', async () => {
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'someone-else', image: image('a') }));
    render(<Shell />);
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
  });

  it('a stored entry that is not an image is ignored', async () => {
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: { id: 3 } }));
    render(<Shell />);
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
  });

  it('while auth is loading the entry stays; signed out deletes it and clears the layers at once', async () => {
    const a = image('a');
    const view = await leaveHome(a);
    view.rerender(<Shell auth={{ status: 'loading' }} />);
    await settle(0);
    expect(stored()).toEqual({ userId: 'u1', image: a });

    view.rerender(<Shell auth={signedOut} suppressed />);
    await settle(0);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
    expect(marked()).toBe(false);
  });

  it('another signed-in user clears the layers at once and never sees the image', async () => {
    const view = await leaveHome(image('a'));
    server.userId = 'u2';
    view.rerender(<Shell auth={signedIn('u2')} />);
    await settle(0);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
  });

  it('a failed page layer is dropped and the home image below stays visible', async () => {
    const view = await leaveHome(image('a'));
    view.rerender(
      <Shell>
        <PageBackdrop image={image('b')} />
      </Shell>,
    );
    await settle();
    expect(shows('b')).toEqual([false, true]);
    fail(layers()[1]);
    await settle(backdropCrossfadeMs * 2);
    expect(shows('a')).toEqual([true]);
  });

  it('a failed remembered image is forgotten, also for the next mount', async () => {
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: image('a') }));
    const view = render(<Shell />);
    await settle();
    expect(shows('a')).toEqual([true]);
    fail(layers()[0]);
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
    view.unmount();
    render(<Shell />);
    await settle(backdropLingerMs * 2);
    expect(layers()).toHaveLength(0);
  });

  it('forgetting the home image clears it from a page without registration', async () => {
    await leaveHome(image('a'));
    act(() => {
      forgetHomeBackdrop();
    });
    await settle(0);
    expect(layers()).toHaveLength(0);
    expect(stored()).toBeNull();
  });

  it('suppressed paints nothing at once and the image returns afterwards', async () => {
    const view = await leaveHome(image('a'));
    view.rerender(<Shell suppressed />);
    await settle(0);
    expect(document.querySelector('.page-backdrop')).toBeNull();
    expect(marked()).toBe(false);
    view.rerender(<Shell />);
    await settle();
    expect(shows('a')).toEqual([true]);
    expect(marked()).toBe(true);
  });

  it('data-backdrop is set exactly while a layer is painted', async () => {
    server.ambientBackdropEnabled = false;
    const { rerender } = render(<Shell />);
    await settle();
    expect(marked()).toBe(false);
    rerender(
      <Shell>
        <PageBackdrop image={image('d')} />
      </Shell>,
    );
    await settle();
    expect(marked()).toBe(true);
    rerender(<Shell />);
    await settle(backdropLingerMs - 100);
    expect(marked()).toBe(true);
    await settle(200);
    expect(marked()).toBe(false);
  });

  it('without storage nothing throws and the image is remembered in memory', async () => {
    vi.stubGlobal('localStorage', undefined);
    await leaveHome(image('a'));
    expect(shows('a')).toEqual([true]);
  });

  it('a storage that throws does not break remembering', async () => {
    const denied = () => {
      throw new Error('denied');
    };
    vi.stubGlobal('localStorage', { getItem: denied, setItem: denied, removeItem: denied });
    await leaveHome(image('a'));
    expect(shows('a')).toEqual([true]);
  });
});

describe('home page and the remembered image (D151)', () => {
  function renderHome(libraries: Promise<unknown[]>) {
    const fetch = (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/libraries') return libraries.then((l) => json(l));
      if (path === '/api/v1/users/me') return Promise.resolve(json({ id: 'u1', name: 'anna' }));
      if (path === '/api/v1/home') return Promise.resolve(json({ hubs: [] }));
      return Promise.resolve(json({}, 501));
    };
    const events = { subscribe: () => () => undefined } as unknown as EventHub;
    const appServices: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
    const router = createRouter({ routeTree: createRootRoute({ component: BrowseHomePage }), history: createMemoryHistory({ initialEntries: ['/'] }) });
    const queries = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <ServicesProvider services={appServices}>
        <QueryClientProvider client={queries}>
          <RouterProvider router={router} />
        </QueryClientProvider>
      </ServicesProvider>,
    );
    return queries;
  }

  it('forgets it once home and libraries are loaded without a carousel', async () => {
    vi.useRealTimers();
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify({ userId: 'u1', image: image('a') }));
    renderHome(Promise.resolve([{ id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null }]));
    await waitFor(() => {
      expect(stored()).toBeNull();
    });
  });

  it('keeps it while the libraries are still loading', async () => {
    vi.useRealTimers();
    const entry = { userId: 'u1', image: image('a') };
    localStorage.setItem(homeBackdropStorageKey, JSON.stringify(entry));
    const queries = renderHome(new Promise<unknown[]>(() => undefined));
    await waitFor(() => {
      expect(queries.getQueryState(itemKeys.home())?.status).toBe('success');
    });
    expect(stored()).toEqual(entry);
  });
});
