import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { Image } from './Image';
import type { ItemImage } from './items';
import { backdropCrossfadeMs, backdropKey, backdropLingerMs, PageBackdrop, PageBackdropHost } from './PageBackdrop';

function services(): AppServices {
  const fetch = () =>
    Promise.resolve(new Response(JSON.stringify({ backdropEnabled: true, themeMusicEnabled: false, themeVolume: 0 }), { headers: { 'content-type': 'application/json' } }));
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
}

const svc = services();
let client: QueryClient;

function Shell({ children }: { readonly children?: ReactNode }) {
  return (
    <ServicesProvider services={svc}>
      <QueryClientProvider client={client}>
        <PageBackdropHost />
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
const load = (layer: Element) => {
  const img = layer.querySelector('img');
  if (img !== null) fireEvent.load(img);
};

beforeEach(() => {
  vi.useFakeTimers();
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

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

    if (top !== undefined) load(top);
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
    if (top !== undefined) load(top);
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
});
