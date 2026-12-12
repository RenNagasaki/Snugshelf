import { describe, expect, it } from 'vitest';
import {
  chunk,
  embedUrl,
  handshakeMessages,
  parseChannelInputs,
  parsePlayerMessage,
  playerFailure,
  reachedWatched,
  startSeconds,
  storablePosition,
} from './model';
import { parseYouTubeLibrarySearch } from './search';

describe('follow input', () => {
  it('splits on lines, commas and spaces, trims and keeps the first of duplicates', () => {
    expect(parseChannelInputs(' UCaaaaaaaaaaaaaaaaaaaaaa,\n\n@name  https://www.youtube.com/@name\r\nUCaaaaaaaaaaaaaaaaaaaaaa ')).toEqual([
      'UCaaaaaaaaaaaaaaaaaaaaaa',
      '@name',
      'https://www.youtube.com/@name',
    ]);
    expect(parseChannelInputs(' \n , ')).toEqual([]);
  });

  it('chunks at the size and keeps the rest', () => {
    expect(chunk([1, 2, 3, 4, 5], 2)).toEqual([[1, 2], [3, 4], [5]]);
    expect(chunk([], 100)).toEqual([]);
  });
});

describe('embed', () => {
  it('uses youtube-nocookie with the js api, the page origin and the whole-second start', () => {
    expect(embedUrl('AAAAAAAAAA1', 'https://media.example', 95.7)).toBe(
      'https://www.youtube-nocookie.com/embed/AAAAAAAAAA1?enablejsapi=1&origin=https%3A%2F%2Fmedia.example&rel=0&playsinline=1&start=95',
    );
    expect(embedUrl('AAAAAAAAAA1', 'http://localhost:8420', 0)).not.toContain('start=');
  });

  it('resumes only an unwatched video from five seconds on', () => {
    expect(startSeconds({ watched: false, positionSeconds: 95 })).toBe(95);
    expect(startSeconds({ watched: false, positionSeconds: '4' })).toBe(0);
    expect(startSeconds({ watched: true, positionSeconds: 95 })).toBe(0);
    expect(startSeconds({ watched: false, positionSeconds: null })).toBe(0);
  });

  it('starts the deliveries and subscribes state and error events', () => {
    expect(handshakeMessages('v1').map((m) => JSON.parse(m) as unknown)).toEqual([
      { event: 'listening', id: 'v1', channel: 'widget' },
      { event: 'command', func: 'addEventListener', args: ['onReady'], id: 'v1', channel: 'widget' },
      { event: 'command', func: 'addEventListener', args: ['onStateChange'], id: 'v1', channel: 'widget' },
      { event: 'command', func: 'addEventListener', args: ['onError'], id: 'v1', channel: 'widget' },
    ]);
  });
});

describe('player messages', () => {
  it('reads progress, state and errors', () => {
    expect(parsePlayerMessage('{"event":"infoDelivery","info":{"currentTime":12.5,"duration":100,"playerState":1}}')).toEqual({
      kind: 'progress',
      currentTime: 12.5,
      duration: 100,
      state: 1,
    });
    expect(parsePlayerMessage('{"event":"initialDelivery","info":{"duration":60}}')).toEqual({ kind: 'progress', currentTime: null, duration: 60, state: null });
    expect(parsePlayerMessage('{"event":"onStateChange","info":0}')).toEqual({ kind: 'state', state: 0 });
    expect(parsePlayerMessage('{"event":"onError","info":150}')).toEqual({ kind: 'error', code: 150 });
    expect(parsePlayerMessage('{"event":"onReady"}')).toEqual({ kind: 'ready' });
  });

  it('ignores anything else', () => {
    expect(parsePlayerMessage({ event: 'onReady' })).toBeNull();
    expect(parsePlayerMessage('not json')).toBeNull();
    expect(parsePlayerMessage('null')).toBeNull();
    expect(parsePlayerMessage('{"event":"infoDelivery","info":{"volume":50}}')).toBeNull();
    expect(parsePlayerMessage('{"event":"onError","info":"100"}')).toBeNull();
    expect(parsePlayerMessage('{"event":"infoDelivery","info":{"currentTime":"NaN"}}')).toBeNull();
    expect(parsePlayerMessage(`{"event":"onReady","pad":"${'x'.repeat(100_001)}"}`)).toBeNull();
  });

  it('maps error codes to removed, embedding refused and failed', () => {
    expect([100, 101, 150, 2, 5].map(playerFailure)).toEqual(['unavailable', 'embedBlocked', 'embedBlocked', 'failed', 'failed']);
  });

  it('counts as watched from 90 % and only with a duration', () => {
    expect(reachedWatched(89.9, 100)).toBe(false);
    expect(reachedWatched(90, 100)).toBe(true);
    expect(reachedWatched(10, 0)).toBe(false);
  });

  it('stores whole seconds within the server limits', () => {
    expect([storablePosition(12.9), storablePosition(-3), storablePosition(10_000_000)]).toEqual([12, 0, 604_800]);
  });
});

describe('library search', () => {
  it('keeps import id and error code, drops empty, foreign and oversized values', () => {
    expect(parseYouTubeLibrarySearch({ import: 'abc', importError: 'youtube.oauth_denied' })).toEqual({ import: 'abc', importError: 'youtube.oauth_denied' });
    expect(parseYouTubeLibrarySearch({ import: '', importError: 5 })).toEqual({});
    expect(parseYouTubeLibrarySearch({ import: 'x'.repeat(201) })).toEqual({});
  });
});
