import { QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { ApiError } from '../api/problem';
import { ServicesProvider } from '../app/context';
import { liveTvKeys, useAudioPins, useAudioTracks, useChannel, useClips, useGuide, usePutLogo, useSchedule } from './api';
import { useChannelEvents } from './events';
import { fakeServices, json, problem, route, testQueryClient, type Handler } from './testHarness';

afterEach(() => {
  cleanup();
});

function hook<T>(use: () => T, handler: Handler) {
  const fake = fakeServices(handler);
  const client = testQueryClient();
  const wrapper = ({ children }: { readonly children: ReactNode }) => (
    <ServicesProvider services={fake.services}>
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    </ServicesProvider>
  );
  return { ...fake, client, result: renderHook(use, { wrapper }).result };
}

describe('Live TV hooks', () => {
  it('sends a logo as the raw file with its own content type', async () => {
    const { calls, result } = hook(usePutLogo, (call) => (route(call, 'PUT', '/api/v1/channels/c1/logo') ? json({ logoUrl: 'api/v1/channels/c1/logo?v=abc' }) : undefined));
    const file = new File(['PNGDATA'], 'logo.png', { type: 'image/png' });

    let answer: unknown;
    await act(async () => {
      answer = await result.current.mutateAsync({ id: 'c1', file });
    });

    expect(answer).toEqual({ logoUrl: 'api/v1/channels/c1/logo?v=abc' });
    expect(calls.map((c) => [c.method, c.path, c.contentType, c.body])).toEqual([['PUT', '/api/v1/channels/c1/logo', 'image/png', 'PNGDATA']]);
  });

  it('turns a 415 of the logo upload into its problem code', async () => {
    const { result } = hook(usePutLogo, () => problem('logo.unsupported', 415));
    const file = new File(['GIF'], 'logo.webp', { type: 'image/webp' });

    let failure: unknown;
    await act(async () => {
      await result.current.mutateAsync({ id: 'c1', file }).catch((error: unknown) => {
        failure = error;
      });
    });
    expect(failure instanceof ApiError ? [failure.problem.status, failure.problem.code] : failure).toEqual([415, 'logo.unsupported']);
  });

  it('asks the guide for the window and the given channels', async () => {
    const { calls, result } = hook(() => useGuide('2026-06-01T10:00:00.000Z', '2026-06-01T16:00:00.000Z', ['c1', 'c2']), () => json([]));
    await waitFor(() => {
      expect(result.current.data).toEqual([]);
    });
    expect(calls[0]?.query.get('from')).toBe('2026-06-01T10:00:00.000Z');
    expect(calls[0]?.query.get('to')).toBe('2026-06-01T16:00:00.000Z');
    expect(calls[0]?.query.getAll('channelIds')).toEqual(['c1', 'c2']);
  });

  it('pages clips by nextCursor with the filter', async () => {
    const { calls, result } = hook(
      () => useClips({ libraryId: 'lib-1', tag: 'bumper' }),
      (call) => json(call.query.get('cursor') === null ? { items: [], nextCursor: 'k2' } : { items: [], nextCursor: null }),
    );
    await waitFor(() => {
      expect(result.current.hasNextPage).toBe(true);
    });
    await act(async () => {
      await result.current.fetchNextPage();
    });
    await waitFor(() => {
      expect(result.current.hasNextPage).toBe(false);
    });
    expect(result.current.data?.pages).toEqual([{ items: [], nextCursor: 'k2' }, { items: [], nextCursor: null }]);
    expect(calls.map((c) => c.query.toString())).toEqual(['libraryId=lib-1&tag=bumper', 'libraryId=lib-1&tag=bumper&cursor=k2']);
  });
});

describe('channel events', () => {
  const view = { id: 'c1', version: 3 };

  it('refetches an open channel into its 404 on removed and drops the schedule from the cache', async () => {
    let removed = false;
    const { result, send, client, calls } = hook(
      () => {
        useChannelEvents();
        return useChannel('c1');
      },
      (call) => {
        if (route(call, 'GET', '/api/v1/channels/c1')) return removed ? problem('channel.not_found', 404) : json(view);
        return route(call, 'GET', '/api/v1/channels') ? json([]) : undefined;
      },
    );
    await waitFor(() => {
      expect(result.current.data).toEqual(view);
    });
    client.setQueryData(liveTvKeys.schedule('c1'), { blocks: [], fillers: [], version: 1 });

    removed = true;
    send('channel', { type: 'channel', channelId: 'c1', change: 'removed' });

    await waitFor(() => {
      const error = result.current.error;
      expect(error instanceof ApiError ? error.problem.code : error).toBe('channel.not_found');
    });
    expect(result.current.data).toBeUndefined();
    expect(client.getQueryData(liveTvKeys.schedule('c1'))).toBeUndefined();
    expect(calls.filter((c) => c.path === '/api/v1/channels/c1')).toHaveLength(2);
  });

  it('removes an unobserved channel without a request', () => {
    const { send, client, calls } = hook(useChannelEvents, () => undefined);
    client.setQueryData(liveTvKeys.channel('c9'), view);

    send('channel', { type: 'channel', channelId: 'c9', change: 'removed' });

    expect(client.getQueryCache().find({ queryKey: liveTvKeys.channel('c9') })).toBeUndefined();
    expect(calls.filter((c) => c.path === '/api/v1/channels/c9')).toEqual([]);
  });

  it('never refetches an open schedule on updated or programs, but the channel on updated', async () => {
    const { result, send, calls } = hook(
      () => {
        useChannelEvents();
        return [useSchedule('c1'), useChannel('c1')] as const;
      },
      (call) => {
        if (route(call, 'GET', '/api/v1/channels/c1/schedule')) return json({ blocks: [], fillers: [], version: 1 });
        if (route(call, 'GET', '/api/v1/channels/c1')) return json(view);
        return undefined;
      },
    );
    await waitFor(() => {
      expect(result.current[1].data).toEqual(view);
    });

    send('channel', { type: 'channel', channelId: 'c1', change: 'programs' });
    send('channel', { type: 'channel', channelId: 'c1', change: 'updated' });

    await waitFor(() => {
      expect(calls.filter((c) => c.path === '/api/v1/channels/c1')).toHaveLength(2);
    });
    expect(calls.filter((c) => c.path === '/api/v1/channels/c1/schedule')).toHaveLength(1);
  });

  it('refetches the audio pins and tracks of the channel on updated, not those of another channel', async () => {
    const tracks = { itemId: 'm1', title: 'Movie', mediaVersionId: 'v1', versions: [], tracks: [], pinnedIndex: null, ruleIndex: null };
    const { result, send, calls } = hook(
      () => {
        useChannelEvents();
        return [useAudioPins('c1'), useAudioTracks('c1', 'm1'), useAudioPins('c2')] as const;
      },
      (call) => {
        if (call.method === 'GET' && call.path.endsWith('/audio-pins')) return json({ items: [] });
        if (route(call, 'GET', '/api/v1/channels/c1/audio-pins/m1')) return json(tracks);
        return undefined;
      },
    );
    await waitFor(() => {
      expect(result.current.map((q) => q.isSuccess)).toEqual([true, true, true]);
    });

    send('channel', { type: 'channel', channelId: 'c1', change: 'updated' });

    await waitFor(() => {
      expect(calls.filter((c) => c.path.startsWith('/api/v1/channels/c1/audio-pins'))).toHaveLength(4);
    });
    expect(calls.filter((c) => c.path === '/api/v1/channels/c2/audio-pins')).toHaveLength(1);
  });
});
