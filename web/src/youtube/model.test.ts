import { describe, expect, it } from 'vitest';
import {
  embedUrl,
  handshakeMessages,
  isVideoSource,
  parsePlayerMessage,
  playerFailure,
  reachedWatched,
  startSeconds,
  storablePosition,
} from './model';
import { parseYouTubeAccountSearch, parseYouTubeWatchSearch, videoSource } from './search';

describe('embed', () => {
  it('uses youtube-nocookie with the js api, the page origin and the whole-second start', () => {
    expect(embedUrl('AAAAAAAAAA1', 'https://media.example', 95.7)).toBe(
      'https://www.youtube-nocookie.com/embed/AAAAAAAAAA1?enablejsapi=1&origin=https%3A%2F%2Fmedia.example&rel=0&playsinline=1&start=95',
    );
    expect(embedUrl('AAAAAAAAAA1', 'http://localhost:8420', 0)).not.toContain('start=');
  });

  it('asks for autoplay only when the countdown started the video', () => {
    expect(new URL(embedUrl('AAAAAAAAAA1', 'https://media.example', 0, true)).searchParams.get('autoplay')).toBe('1');
    expect(new URL(embedUrl('AAAAAAAAAA1', 'https://media.example', 0)).searchParams.has('autoplay')).toBe(false);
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

describe('video source', () => {
  it('accepts the feed, a channel id and a playlist id, nothing else', () => {
    expect(['feed', 'channel:UCaaaaaaaaaaaaaaaaaaaaaa', 'playlist:PLabc_-1'].map(isVideoSource)).toEqual([true, true, true]);
    expect(['', 'feeds', 'channel:UCshort', 'channel:XXaaaaaaaaaaaaaaaaaaaaaa', 'playlist:', 'playlist:a/b', 'search:x'].map(isVideoSource)).toEqual([
      false, false, false, false, false, false, false,
    ]);
  });
});

describe('search', () => {
  it('keeps a known source, a playlist position and autoplay=1, drops the rest', () => {
    expect(parseYouTubeWatchSearch({ from: 'playlist:PLabc', position: '3', autoplay: 1 })).toEqual({ from: 'playlist:PLabc', position: 3, autoplay: 1 });
    expect(parseYouTubeWatchSearch({ from: 'elsewhere', position: -1, autoplay: 2 })).toEqual({});
    expect(parseYouTubeWatchSearch({ from: 'feed', position: 1.5, autoplay: 0 })).toEqual({ from: 'feed' });
    expect(videoSource({ from: 'playlist:PLabc', position: 0 })).toEqual({ from: 'playlist:PLabc', position: 0 });
    expect(videoSource({ position: 4 })).toBeUndefined();
  });

  it('keeps the link error code, drops empty and oversized values', () => {
    expect(parseYouTubeAccountSearch({ linkError: 'youtube.oauth_denied' })).toEqual({ linkError: 'youtube.oauth_denied' });
    expect(parseYouTubeAccountSearch({ linkError: '' })).toEqual({});
    expect(parseYouTubeAccountSearch({ linkError: 'x'.repeat(101) })).toEqual({});
  });
});
