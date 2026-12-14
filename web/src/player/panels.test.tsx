import { itemSlotProps } from '../item/slots';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import { activityTitle, AdminDashboardPage } from '../pages/activity';
import { keepQuotaPatch, limitsPatch, limitValue } from '../users/patches';
import type { ItemDetail } from '../ui/items';
import type { DecideResponse } from './playbackMachine';
import { parseSessionEvent } from './sessionEvents';
import { ShowPrefsPanel } from './ShowPrefsPanel';
import { formatTicks } from './time';
import { TrackMenu } from './TrackMenu';

afterEach(cleanup);

beforeAll(async () => {
  await initI18n(['en']);
});

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
const signedIn: AuthState = { status: 'signedIn', userId: 'u-1', role: 'admin', deviceId: 'd-1' };

function renderWith(fetch: (request: Request) => Promise<Response>, node: ReactNode, listeners: ((e: ServerEvent) => void)[] = []) {
  const session = { subscribe: () => () => undefined, getState: () => signedIn } as unknown as AuthSession;
  const events = {
    subscribe: (fn: (e: ServerEvent) => void) => {
      listeners.push(fn);
      return () => undefined;
    },
  } as unknown as EventHub;
  const app: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={app}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{node}</QueryClientProvider>
    </ServicesProvider>,
  );
}

describe('ShowPrefsPanel (D83)', () => {
  it('nur für Serien; lädt, speichert per PUT (leer = null) und meldet gespeichert', async () => {
    const requests: { method: string; url: string; body: unknown }[] = [];
    const fetch = async (request: Request) => {
      const body: unknown = request.method === 'PUT' ? await request.json() : undefined;
      requests.push({ method: request.method, url: new URL(request.url).pathname, body });
      if (request.url.endsWith('/playback/languages')) return json([{ code: 'ger', bcp47: 'de' }, { code: 'eng', bcp47: 'en' }]);
      if (request.method === 'PUT') return json(body);
      return json({ audioLang: 'ger', subtitleMode: null, subtitleLang: null });
    };
    renderWith(fetch, <ShowPrefsPanel {...itemSlotProps({ id: 'm-1', kind: 'movie', title: 'Film', externalIds: {} } as unknown as ItemDetail)} />);
    expect(requests).toHaveLength(0);
    cleanup();

    renderWith(fetch, <ShowPrefsPanel {...itemSlotProps({ id: 'show-1', kind: 'show', title: 'Show', externalIds: {} } as unknown as ItemDetail)} />);
    const audio = await screen.findByLabelText('Audio language');
    await screen.findAllByRole('option', { name: 'German' });
    expect((audio as HTMLSelectElement).value).toBe('ger');
    fireEvent.change(screen.getByLabelText('Subtitles'), { target: { value: 'always' } });
    fireEvent.change(screen.getByLabelText('Subtitle language'), { target: { value: 'eng' } });
    fireEvent.change(audio, { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save show tracks' }));
    expect(await screen.findByText('Track settings for this show saved.')).toBeDefined();
    const put = requests.find((r) => r.method === 'PUT');
    expect(put).toEqual({ method: 'PUT', url: '/api/v1/items/show-1/playback-prefs', body: { audioLang: null, subtitleMode: 'always', subtitleLang: 'eng' } });
  });
});

const track = (streamId: string, extra: Record<string, unknown> = {}) => ({
  streamId,
  language: 'en',
  title: null,
  codec: null,
  channels: null,
  forced: false,
  default: false,
  image: false,
  ...extra,
});

describe('TrackMenu (D84)', () => {
  const decision = {
    sessionId: 's-1',
    mode: 'directPlay',
    reasons: [],
    streamUrl: 'x',
    subtitles: [],
    startPositionTicks: 0,
    audioTracks: [track('a-1', { codec: 'aac', channels: 2 }), track('a-2', { language: 'de', codec: 'ac3', channels: 6 })],
    subtitleTracks: [track('t-1'), track('p-1', { image: true, codec: 'pgs' })],
    audioStreamId: 'a-1',
    subtitleStreamId: null,
    subtitleBurned: false,
  } as unknown as DecideResponse;

  it('Auswahl aus decide, Wechsel ruft onChange mit Spur bzw. subtitleOff; Bild-Untertitel mit Hinweis', async () => {
    const onChange = vi.fn(() => Promise.resolve());
    renderWith(() => json({}), <TrackMenu decision={decision} onChange={onChange} />);
    const audio = screen.getByLabelText<HTMLSelectElement>('Audio');
    expect(audio.value).toBe('a-1');
    expect(screen.getByRole('option', { name: 'German · ac3 6ch' })).toBeDefined();
    expect(screen.getByRole('option', { name: 'English · pgs · burned in' })).toBeDefined();
    fireEvent.change(audio, { target: { value: 'a-2' } });
    await waitFor(() => {
      expect(onChange).toHaveBeenCalledWith({ audioStreamId: 'a-2' });
    });
    fireEvent.change(screen.getByLabelText('Subtitles'), { target: { value: 'p-1' } });
    expect(onChange).toHaveBeenLastCalledWith({ subtitleStreamId: 'p-1' });
    cleanup();

    renderWith(() => json({}), <TrackMenu decision={{ ...decision, subtitleStreamId: 'p-1', subtitleBurned: true }} onChange={onChange} />);
    expect(screen.getByText(/burned into the video/)).toBeDefined();
    fireEvent.change(screen.getByLabelText('Subtitles'), { target: { value: 'off' } });
    expect(onChange).toHaveBeenLastCalledWith({ subtitleOff: true });
  });

  it('Fehler des Wechsels (429) zeigt den Text', async () => {
    const { ApiError } = await import('../api/problem');
    const onChange = vi.fn(() => Promise.reject(new ApiError({ status: 429, code: 'playback.limit_reached' })));
    renderWith(() => json({}), <TrackMenu decision={decision} onChange={onChange} />);
    fireEvent.change(screen.getByLabelText('Audio'), { target: { value: 'a-2' } });
    expect((await screen.findByRole('alert')).textContent).toMatch(/limit is reached/);
  });
});

describe('Admin „Aktivität“', () => {
  const row = {
    sessionId: 's-9',
    userId: 'u-2',
    deviceId: 'd-2',
    itemId: 'e-1',
    mode: 'transcode',
    reasons: ['subtitle_burn_in'],
    state: 'active',
    isRemote: true,
    positionTicks: 37_230_000_000,
    paused: false,
    startedAt: '2026-11-23T10:00:00Z',
    lastStreamedAt: '2026-11-23T10:05:00Z',
    userName: 'bob',
    deviceName: 'Firefox',
    itemTitle: 'Pilot',
    encoder: 'libx264',
    showTitle: 'Show',
    seasonNumber: 1,
    episodeNumber: 2,
  };

  it('Titel mit Serie und S/E, Position als Zeit', () => {
    expect(activityTitle(row)).toBe('Show · S01E02 · Pilot');
    expect(activityTitle({ ...row, showTitle: null })).toBe('Pilot');
    expect(formatTicks(37_230_000_000)).toBe('1:02:03');
    expect(formatTicks(650_000_000)).toBe('1:05');
  });

  it('Liste, Stoppen per DELETE, Event session lädt neu', async () => {
    const calls: string[] = [];
    let rows = [row];
    const listeners: ((e: ServerEvent) => void)[] = [];
    const fetch = (request: Request) => {
      const path = new URL(request.url).pathname;
      calls.push(`${request.method} ${path}`);
      if (path === '/api/v1/activity') return json(rows);
      if (path === '/api/v1/system/resources') return json({ intervalSeconds: 2, cpuCores: 4, memoryLimitBytes: 8e9, gpu: null, gpuUnavailable: 'notConfigured', samples: [] });
      if (path === '/api/v1/system/transcoding')
        return json({ hardware: 'none', videoEncoders: ['libx264'], hardwareAvailable: true, processes: 1, usedBytes: 2e9, maxSizeBytes: null, selfTest: null });
      return json({ id: 's-9', itemId: 'e-1', mode: 'transcode', state: 'ended', endReason: 'stopped' });
    };
    renderWith(fetch, <AdminDashboardPage />, listeners);
    expect(await screen.findByRole('rowheader', { name: 'Show · S01E02 · Pilot' })).toBeDefined();
    expect(screen.getByText('bob (remote)')).toBeDefined();
    expect(screen.getByText('Transcode (subtitles drawn into the picture)')).toBeDefined();
    expect(screen.getByText('1:02:03')).toBeDefined();
    expect(await screen.findByText('not run yet')).toBeDefined();
    rows = [];
    fireEvent.click(screen.getByRole('button', { name: 'Stop Show · S01E02 · Pilot for bob' }));
    expect(await screen.findByText('Nothing is playing right now.')).toBeDefined();
    expect(calls).toContain('DELETE /api/v1/sessions/s-9');

    rows = [row];
    for (const l of listeners) l({ id: '1', type: 'session', data: JSON.stringify({ sessionId: 's-9', state: 'active' }) });
    expect(await screen.findByRole('rowheader', { name: 'Show · S01E02 · Pilot' })).toBeDefined();
  });

  it('parseSessionEvent liest das Event session', () => {
    expect(parseSessionEvent({ id: '1', type: 'session', data: '{"sessionId":"s","userId":"u","itemId":"i","state":"ended","endReason":"replaced"}' })).toEqual({
      sessionId: 's',
      userId: 'u',
      itemId: 'i',
      state: 'ended',
      endReason: 'replaced',
    });
    expect(parseSessionEvent({ id: '1', type: 'job', data: '{}' })).toBeUndefined();
    expect(parseSessionEvent({ id: '1', type: 'session', data: 'kaputt' })).toBeUndefined();
  });
});

describe('Limits je User (M-4)', () => {
  it('leer sendet 0 (unbegrenzt), Mbit/s → bit/s, negativ → null', () => {
    expect(limitsPatch('', '', '')).toEqual({ maxStreams: 0, maxTranscodes: 0, maxRemoteBitrate: 0 });
    expect(limitsPatch('2', '1', '8,5')).toEqual({ maxStreams: 2, maxTranscodes: 1, maxRemoteBitrate: 8_500_000 });
    expect(limitsPatch('-1', '', '')).toBeNull();
    expect(limitsPatch('', 'x', '')).toBeNull();
    expect(keepQuotaPatch('')).toEqual({ maxKeepMarks: 0 });
    expect(keepQuotaPatch('20')).toEqual({ maxKeepMarks: 20 });
    expect(keepQuotaPatch('-3')).toBeNull();
    expect(limitValue(0)).toBe('');
    expect(limitValue(null)).toBe('');
    expect(limitValue(3)).toBe('3');
    expect(limitValue(8_500_000, 1_000_000)).toBe('8.5');
  });
});
