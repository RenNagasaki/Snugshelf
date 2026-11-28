import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { PreviewFrames, previewDelayMs, previewStepMs, usePreview } from './PreviewSlideshow';

function Tile() {
  const preview = usePreview('m1');
  return (
    <div data-testid="tile" {...preview.handlers}>
      <PreviewFrames urls={preview.urls} frame={preview.frame} />
    </div>
  );
}

function renderTile(requests: string[]) {
  const fetch = (request: Request) => {
    requests.push(new URL(request.url).pathname);
    return Promise.resolve(new Response(JSON.stringify({ urls: ['p/0', 'p/1', 'p/2'] }), { status: 200, headers: { 'Content-Type': 'application/json' } }));
  };
  const services: AppServices = {
    baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub,
  };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient()}>
        <Tile />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

const active = () => document.querySelector('.trickplay-frame-active')?.getAttribute('src');

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('usePreview (D126)', () => {
  it('loads only after lingering, then steps through the frames and stops on leave', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const requests: string[] = [];
    renderTile(requests);
    const tile = screen.getByTestId('tile');

    fireEvent.mouseEnter(tile);
    act(() => {
      vi.advanceTimersByTime(previewDelayMs - 50);
    });
    fireEvent.mouseLeave(tile);
    act(() => {
      vi.advanceTimersByTime(previewDelayMs);
    });
    expect(requests).toEqual([]);

    fireEvent.mouseEnter(tile);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(previewDelayMs + 10);
    });
    expect(requests).toEqual(['/api/v1/items/m1/previews']);
    await waitFor(() => {
      expect(active()).toBe('/base/p/0');
    });
    act(() => {
      vi.advanceTimersByTime(previewStepMs);
    });
    expect(active()).toBe('/base/p/1');

    fireEvent.mouseLeave(tile);
    expect(document.querySelector('.trickplay-frames')).toBeNull();
  });
});
