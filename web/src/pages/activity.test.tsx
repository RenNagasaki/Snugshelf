import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminDashboardPage } from './activity';

const json = (body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));

const row = {
  sessionId: 's-9',
  userId: 'u-2',
  deviceId: 'd-2',
  itemId: 'm-1',
  mode: 'directPlay',
  reasons: [],
  state: 'active',
  isRemote: false,
  positionTicks: 0,
  paused: false,
  startedAt: '2026-11-23T10:00:00Z',
  lastStreamedAt: '2026-11-23T10:05:00Z',
  userName: 'bob',
  deviceName: 'Firefox',
  itemTitle: 'Alpha',
  encoder: null,
  showTitle: null,
  seasonNumber: null,
  episodeNumber: null,
};

function renderPage() {
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/activity') return json([row]);
    if (path === '/api/v1/system/resources') return json({ intervalSeconds: 2, cpuCores: 4, memoryLimitBytes: 8e9, gpu: null, gpuUnavailable: 'notConfigured', samples: [] });
    return json({ hardware: 'none', videoEncoders: [], hardwareAvailable: true, processes: 0, usedBytes: 0, maxSizeBytes: null, selfTest: null });
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <AdminDashboardPage />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('admin dashboard stop button (D153)', () => {
  it('is an icon button named after title and user, without visible text, drawing the stop symbol', async () => {
    renderPage();
    const stop = await screen.findByRole('button', { name: 'Stop Alpha for bob' });
    expect([stop.textContent, stop.querySelector('path')?.getAttribute('d'), stop.getAttribute('data-tip')]).toEqual(['', iconPaths.stop, 'Stop Alpha for bob']);
  });
});
