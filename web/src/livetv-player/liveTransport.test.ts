import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { formatTime } from '../livetv/time';
import type { SeekTimeline } from '../player/transport';
import type { LiveEngine, LiveEngineState, LiveProgramState, ProgramView } from './engine';
import { transportTickMs, useLiveTransport } from './liveTransport';
import { registerStitchEngine, stitchMutedEvent } from './stitch';

const program: ProgramView = {
  id: 7,
  itemId: 'i7',
  title: 'Probe',
  role: 'content',
  startsAt: '2026-12-02T20:00:00Z',
  endsAt: '2026-12-02T21:00:00Z',
  inPointMs: 0,
  outPointMs: 3_600_000,
};
const running: LiveProgramState = { program, next: null };
const shownAt = '2026-12-02T20:41:00.000Z';
const range = { start: new Date('2026-12-02T20:00:00.000Z'), end: new Date('2026-12-02T20:41:10.000Z') };

function fakeEngine(options: { readonly canSeek: boolean }) {
  const calls: string[] = [];
  let shown: Date | null = new Date(shownAt);
  const engine: LiveEngine = {
    canGoLive: true,
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
    pause: () => {
      calls.push('pause');
    },
    resume: () => {
      calls.push('resume');
      return Promise.resolve();
    },
    goLive: () => Promise.resolve(),
    setMuted: (muted) => {
      calls.push(`muted:${String(muted)}`);
    },
    setVolume: (volume) => {
      calls.push(`volume:${String(volume)}`);
    },
    canSeek: options.canSeek,
    seekRange: () => (options.canSeek ? range : null),
    seekTo: (at) => {
      calls.push(`seekTo:${at.toISOString()}`);
      return Promise.resolve();
    },
    pictureInPictureElement: () => null,
    shownAt: () => shown,
  };
  return {
    engine,
    calls,
    setShown: (at: string | null) => {
      shown = at === null ? null : new Date(at);
    },
  };
}

interface Props {
  readonly engine: LiveEngine | null;
  readonly engineState: LiveEngineState;
  readonly behindLiveMs: number;
  readonly program: LiveProgramState | null;
}

function renderTransport(initial: Props, onPause: () => void = () => undefined) {
  return renderHook((props: Props) => useLiveTransport(props.engine, props.engineState, props.behindLiveMs, props.program, onPause), { initialProps: initial });
}

const seekTimeline = (timeline: unknown): SeekTimeline => {
  const value = timeline as SeekTimeline | null;
  if (value?.kind !== 'seek') throw new Error('no seek timeline');
  return value;
};

beforeAll(async () => {
  await initI18n(['en']);
});

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('useLiveTransport: time text', () => {
  it.each([
    { behindLiveMs: 0, text: `LIVE · ${formatTime(shownAt, 'en')}` },
    { behindLiveMs: 200, text: `LIVE · ${formatTime(shownAt, 'en')}` },
    { behindLiveMs: 133_000, text: '-2:13' },
    { behindLiveMs: 3_723_000, text: '-1:02:03' },
  ])('behind live by $behindLiveMs ms reads "$text"', ({ behindLiveMs, text }) => {
    const fake = fakeEngine({ canSeek: true });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs, program: running });
    const timeline = seekTimeline(result.current.timeline);
    expect(timeline.format(timeline.position).time).toBe(text);
  });

  it('follows the thumb while scrubbing: 2 min before the range end reads "-2:00"', () => {
    const fake = fakeEngine({ canSeek: true });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    const timeline = seekTimeline(result.current.timeline);
    expect(timeline.format(timeline.end - 120)).toEqual({ time: '-2:00', valueText: '2:00 behind live' });
  });
});

describe('useLiveTransport: live HLS', () => {
  it('seeks over the seek range: 0 is its start, position is the shown time', () => {
    const fake = fakeEngine({ canSeek: true });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    const timeline = seekTimeline(result.current.timeline);
    expect({ start: timeline.start, end: timeline.end, position: timeline.position }).toEqual({ start: 0, end: 2470, position: 2460 });
    timeline.seek(30);
    expect(fake.calls).toEqual(['seekTo:2026-12-02T20:00:30.000Z']);
  });

  it('skips +/-10 s from the shown time and has no rate', () => {
    const fake = fakeEngine({ canSeek: true });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    result.current.skip?.(-10);
    expect(fake.calls).toEqual(['seekTo:2026-12-02T20:40:50.000Z']);
    expect(result.current.rate).toBeNull();
  });

  it('moves the position on the 1 s tick', () => {
    const fake = fakeEngine({ canSeek: true });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    fake.setShown('2026-12-02T20:41:05.000Z');
    act(() => {
      vi.advanceTimersByTime(transportTickMs);
    });
    expect(seekTimeline(result.current.timeline).position).toBe(2465);
  });

  it('pauses through the page and resumes through the engine', () => {
    const fake = fakeEngine({ canSeek: true });
    const paused: string[] = [];
    const { result, rerender } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running }, () => paused.push('page'));
    expect(result.current.paused).toBe(false);
    result.current.togglePlay();
    rerender({ engine: fake.engine, engineState: 'paused', behindLiveMs: 0, program: running });
    expect(result.current.paused).toBe(true);
    result.current.togglePlay();
    expect({ paused, calls: fake.calls }).toEqual({ paused: ['page'], calls: ['resume'] });
  });
});

describe('useLiveTransport: client stitching', () => {
  it('shows the progress of the running program and offers no skip', () => {
    const fake = fakeEngine({ canSeek: false });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    const timeline = result.current.timeline;
    if (timeline?.kind !== 'progress') throw new Error('no progress');
    expect(timeline.fraction).toBeCloseTo(41 / 60, 10);
    expect(timeline.format().time).toBe(`LIVE · ${formatTime(shownAt, 'en')}`);
    expect(result.current.skip).toBeNull();
    expect(result.current.pictureInPicture).toBeNull();
  });

  it('has no timeline for an item-less program and shows the time text instead', () => {
    const fake = fakeEngine({ canSeek: false });
    const filler: LiveProgramState = { program: { ...program, itemId: null, role: 'fallback', title: '' }, next: null };
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: filler });
    expect(result.current.timeline).toBeNull();
    expect(result.current.timeText).toBe(`LIVE · ${formatTime(shownAt, 'en')}`);
  });

  it('auto-mute shows the transport muted, unmute restores the volume chosen before', () => {
    const fake = fakeEngine({ canSeek: false });
    const overlay = document.createElement('div');
    registerStitchEngine(fake.engine, overlay, { current: () => null, subscribe: () => () => undefined });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    act(() => {
      result.current.setVolume(0.6);
    });
    act(() => {
      overlay.dispatchEvent(new CustomEvent(stitchMutedEvent, { detail: { muted: true } }));
    });
    expect({ muted: result.current.muted, autoMuted: result.current.autoMuted }).toEqual({ muted: true, autoMuted: true });
    act(() => {
      result.current.toggleMute();
    });
    expect({ muted: result.current.muted, volume: result.current.volume, autoMuted: result.current.autoMuted }).toEqual({ muted: false, volume: 0.6, autoMuted: false });
    expect(fake.calls).toEqual(['volume:0.6', 'muted:false']);
  });

  it('unmute after volume 0 restores the last audible volume', () => {
    const fake = fakeEngine({ canSeek: false });
    const { result } = renderTransport({ engine: fake.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    act(() => {
      result.current.setVolume(0.4);
    });
    act(() => {
      result.current.setVolume(0);
    });
    expect(result.current.muted).toBe(true);
    act(() => {
      result.current.toggleMute();
    });
    expect({ muted: result.current.muted, volume: result.current.volume }).toEqual({ muted: false, volume: 0.4 });
    expect(fake.calls).toEqual(['volume:0.4', 'volume:0', 'volume:0.4']);
  });

  it('carries the chosen volume over to the next engine', () => {
    const first = fakeEngine({ canSeek: false });
    const second = fakeEngine({ canSeek: false });
    const { result, rerender } = renderTransport({ engine: first.engine, engineState: 'playing', behindLiveMs: 0, program: running });
    act(() => {
      result.current.setVolume(0.3);
    });
    rerender({ engine: second.engine, engineState: 'starting', behindLiveMs: 0, program: null });
    expect(second.calls).toEqual(['volume:0.3']);
  });
});
