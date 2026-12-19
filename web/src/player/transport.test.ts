import { act, renderHook } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { useMediaState } from './mediaState';
import { useVideoTransport } from './transport';

function setup(runtimeSeconds = 0) {
  const video = document.createElement('video');
  const ref = { current: video };
  const hook = renderHook(() => useVideoTransport(ref, useMediaState(ref, runtimeSeconds)));
  const fire = (type: string) => {
    act(() => {
      video.dispatchEvent(new Event(type));
    });
  };
  return { video, hook, fire };
}

describe('useVideoTransport', () => {
  it('follows the media events: paused, muted, volume', () => {
    const { video, hook, fire } = setup();
    expect(hook.result.current.paused).toBe(true);
    Object.defineProperty(video, 'paused', { configurable: true, get: () => false });
    fire('play');
    expect(hook.result.current.paused).toBe(false);
    video.volume = 0.25;
    video.muted = true;
    fire('volumechange');
    expect(hook.result.current.muted).toBe(true);
    expect(hook.result.current.volume).toBe(0.25);
  });

  it('setVolume sets the element volume; 0 mutes, a later value unmutes', () => {
    const { video, hook } = setup();
    hook.result.current.setVolume(0.4);
    expect(video.volume).toBe(0.4);
    expect(video.muted).toBe(false);
    hook.result.current.setVolume(0);
    expect(video.muted).toBe(true);
    hook.result.current.setVolume(0.7);
    expect(video.volume).toBe(0.7);
    expect(video.muted).toBe(false);
  });

  it('timeline: end = duration, format gives position / duration, seek sets currentTime', () => {
    const { video, hook, fire } = setup();
    Object.defineProperty(video, 'duration', { configurable: true, get: () => 6000 });
    fire('durationchange');
    const timeline = hook.result.current.timeline;
    if (timeline?.kind !== 'seek') throw new Error('expected a seek timeline');
    expect([timeline.start, timeline.end]).toEqual([0, 6000]);
    expect(timeline.format(83)).toEqual({ time: '1:23 / 1:40:00', valueText: '1:23 / 1:40:00' });
    timeline.seek(42);
    expect(video.currentTime).toBe(42);
  });

  it('without a known duration the runtime of the item is the end', () => {
    const { hook } = setup(1500);
    const timeline = hook.result.current.timeline;
    expect(timeline?.kind === 'seek' ? timeline.end : null).toBe(1500);
  });

  it('skip stays within [0, duration]; rate sets the playback rate', () => {
    const { video, hook, fire } = setup();
    Object.defineProperty(video, 'duration', { configurable: true, get: () => 100 });
    fire('durationchange');
    video.currentTime = 95;
    hook.result.current.skip?.(10);
    expect(video.currentTime).toBe(100);
    video.currentTime = 4;
    hook.result.current.skip?.(-10);
    expect(video.currentTime).toBe(0);
    hook.result.current.rate?.set(1.5);
    expect(video.playbackRate).toBe(1.5);
  });
});
