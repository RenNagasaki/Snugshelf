import { act, cleanup, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { scrubSettleMs, useScrub } from './scrub';

describe('useScrub (Zeitleiste ziehen)', () => {
  let commits: number[];

  beforeEach(() => {
    vi.useFakeTimers();
    commits = [];
  });

  afterEach(() => {
    cleanup();
    vi.useRealTimers();
  });

  function setup() {
    return renderHook(() =>
      useScrub((seconds) => {
        commits.push(seconds);
      }),
    );
  }

  const release = (type: 'pointerup' | 'pointercancel' = 'pointerup') => {
    act(() => {
      window.dispatchEvent(new Event(type));
    });
  };

  it('springt beim Ziehen über viele Positionen genau einmal, beim Loslassen', () => {
    const { result } = setup();
    act(() => {
      result.current.start();
    });
    for (const s of [10, 20, 30, 40, 55]) {
      act(() => {
        result.current.change(s);
      });
      act(() => {
        vi.advanceTimersByTime(scrubSettleMs - 50);
      });
    }
    expect(commits).toEqual([]);
    expect(result.current.value).toBe(55);

    release();
    expect(commits).toEqual([55]);
    expect(result.current.value).toBeNull();
  });

  it('springt nach dem Stillhalten schon vor dem Loslassen, danach erst wieder nach erneutem Stillhalten', () => {
    const { result } = setup();
    act(() => {
      result.current.start();
      result.current.change(100);
    });
    act(() => {
      vi.advanceTimersByTime(scrubSettleMs);
    });
    expect(commits).toEqual([100]);
    expect(result.current.value).toBe(100);

    act(() => {
      result.current.change(120);
    });
    act(() => {
      result.current.change(140);
    });
    expect(commits).toEqual([100]);
    act(() => {
      vi.advanceTimersByTime(scrubSettleMs);
    });
    expect(commits).toEqual([100, 140]);

    release();
    expect(commits).toEqual([100, 140]);
  });

  it('springt beim Loslassen nicht ein zweites Mal an dieselbe Stelle', () => {
    const { result } = setup();
    act(() => {
      result.current.start();
      result.current.change(30);
    });
    act(() => {
      vi.advanceTimersByTime(scrubSettleMs);
    });
    release('pointercancel');
    act(() => {
      vi.advanceTimersByTime(scrubSettleMs * 3);
    });
    expect(commits).toEqual([30]);
  });

  it('springt nicht, wenn nur gedrückt und ohne Bewegung losgelassen wird', () => {
    const { result } = setup();
    act(() => {
      result.current.start();
    });
    release();
    expect(commits).toEqual([]);
    expect(result.current.value).toBeNull();
  });

  it('springt ohne Zeiger (Tastatur) sofort bei jeder Änderung', () => {
    const { result } = setup();
    act(() => {
      result.current.change(15);
      result.current.change(25);
    });
    expect(commits).toEqual([15, 25]);
    expect(result.current.value).toBeNull();
  });

  it('springt nach dem Abbau der Zeitleiste nicht mehr', () => {
    const { result, unmount } = setup();
    act(() => {
      result.current.start();
      result.current.change(70);
    });
    unmount();
    vi.advanceTimersByTime(scrubSettleMs * 2);
    window.dispatchEvent(new Event('pointerup'));
    expect(commits).toEqual([]);
  });
});
