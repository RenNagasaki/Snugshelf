import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useServerEvent } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { audioPinsChanged, liveTvKeys } from './api';

/** Client event `channel` (not in OpenAPI, LIVE_TV "Job, lock and event"). */
export const channelEventType = 'channel';

export type ChannelChange = 'updated' | 'programs' | 'removed';

export interface ChannelEvent {
  readonly channelId: string;
  readonly change: ChannelChange;
}

const changes: ReadonlySet<string> = new Set<ChannelChange>(['updated', 'programs', 'removed']);

export function parseChannelEvent(data: string): ChannelEvent | null {
  try {
    const value: unknown = JSON.parse(data);
    if (typeof value !== 'object' || value === null) return null;
    const { channelId, change } = value as Record<string, unknown>;
    if (typeof channelId !== 'string' || typeof change !== 'string' || !changes.has(change)) return null;
    return { channelId, change: change as ChannelChange };
  } catch {
    return null;
  }
}

/** Never touches a schedule that stays: an open schedule editor keeps its own state. */
export function applyChannelEvent(client: QueryClient, event: ChannelEvent): void {
  if (event.change === 'updated') {
    void client.invalidateQueries({ queryKey: liveTvKeys.channel(event.channelId) });
    audioPinsChanged(client, event.channelId);
  }
  if (event.change === 'removed') {
    const channel = client.getQueryCache().find({ queryKey: liveTvKeys.channel(event.channelId), exact: true });
    // An observed channel is reset instead: its data is dropped and the open editor refetches into the 404.
    if (channel !== undefined && channel.getObserversCount() > 0) void client.resetQueries({ queryKey: channel.queryKey, exact: true });
    else client.removeQueries({ queryKey: liveTvKeys.channel(event.channelId), exact: true });
    client.removeQueries({ queryKey: liveTvKeys.schedule(event.channelId), exact: true });
  }
  void client.invalidateQueries({ queryKey: liveTvKeys.channels, exact: true });
  void client.invalidateQueries({ queryKey: liveTvKeys.guidePrefix });
}

/** Keeps the channel queries of the area current; mounted once per livetv page. */
export function useChannelEvents(): void {
  const client = useQueryClient();
  useServerEvent(
    channelEventType,
    useCallback(
      (event: ServerEvent) => {
        const parsed = parseChannelEvent(event.data);
        if (parsed !== null) applyChannelEvent(client, parsed);
      },
      [client],
    ),
  );
}
