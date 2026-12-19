import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { ItemThemeMusic, themeFadeMs, themeLingerMs, ThemeMusicHost } from './ThemeMusic';

class FakeAudio {
  static created: FakeAudio[] = [];
  volume = 1;
  paused = true;
  constructor(readonly src: string) {
    FakeAudio.created.push(this);
  }
  play() {
    this.paused = false;
    return Promise.resolve();
  }
  pause() {
    this.paused = true;
  }
  removeAttribute() {
    return undefined;
  }
  load() {
    return undefined;
  }
}

function services(): AppServices {
  const fetch = (request: Request) => {
    const body = request.url.includes('/playback/presentation')
      ? { backdropEnabled: true, themeMusicEnabled: true, themeVolume: 50 }
      : { id: 'u', name: 'u', role: 'user', themeMusic: true };
    return Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'content-type': 'application/json' } }));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
}

const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
const svc = services();
function Page({ children }: { readonly children?: ReactNode }) {
  return (
    <ServicesProvider services={svc}>
      <QueryClientProvider client={client}>
        <ThemeMusicHost />
        {children}
      </QueryClientProvider>
    </ServicesProvider>
  );
}

async function settle() {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(50);
  });
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true, toFake: ['setTimeout', 'clearTimeout', 'requestAnimationFrame', 'cancelAnimationFrame', 'performance', 'Date'] });
  FakeAudio.created = [];
  vi.stubGlobal('Audio', FakeAudio);
});

afterEach(() => {
  cleanup();
  client.clear();
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

describe('ThemeMusicHost', () => {
  it('keeps playing the same theme when the page changes, even with a fresh token and a loading gap', async () => {
    const view = render(<Page><ItemThemeMusic url="api/v1/items/show/theme?st=a" /></Page>);
    await settle();
    expect(FakeAudio.created.map((a) => a.src)).toEqual(['/base/api/v1/items/show/theme?st=a']);

    view.rerender(<Page />);
    await settle();
    view.rerender(<Page><ItemThemeMusic url="api/v1/items/show/theme?st=b" /></Page>);
    await settle();

    expect(FakeAudio.created).toHaveLength(1);
    expect(FakeAudio.created[0]?.paused).toBe(false);
  });

  it('keeps the variant across a fresh token and switches when the selected variant v changes (D162)', async () => {
    const view = render(<Page><ItemThemeMusic url="api/v1/items/show/theme?st=a&v=t1-100" /></Page>);
    await settle();
    view.rerender(<Page><ItemThemeMusic url="api/v1/items/show/theme?st=b&v=t1-100" /></Page>);
    await settle();
    expect(FakeAudio.created).toHaveLength(1);

    view.rerender(<Page><ItemThemeMusic url="api/v1/items/show/theme?st=c&v=t2-200" /></Page>);
    await settle();
    expect(FakeAudio.created.map((a) => a.src)).toEqual([
      '/base/api/v1/items/show/theme?st=a&v=t1-100',
      '/base/api/v1/items/show/theme?st=c&v=t2-200',
    ]);
  });

  it('switches to another theme and stops after the linger time without any theme', async () => {
    const view = render(<Page><ItemThemeMusic url="api/v1/items/a/theme?st=x" /></Page>);
    await settle();
    view.rerender(<Page><ItemThemeMusic url="api/v1/items/b/theme?st=x" /></Page>);
    await settle();
    expect(FakeAudio.created.map((a) => a.src)).toEqual(['/base/api/v1/items/a/theme?st=x', '/base/api/v1/items/b/theme?st=x']);

    view.rerender(<Page />);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(themeLingerMs - 100);
    });
    expect(FakeAudio.created[1]?.paused).toBe(false);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(200);
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(themeFadeMs + 100);
    });
    expect(FakeAudio.created[1]?.paused).toBe(true);
  });
});
