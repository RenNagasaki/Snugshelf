import { act, renderHook } from '@testing-library/react';
import type { KeyboardEvent } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { idleMs, useStageControls, type StageControlsOptions } from './stageControls';
import type { PlayerTransport } from './transport';

afterEach(() => {
  vi.useRealTimers();
});

function transport(skip: PlayerTransport['skip']): PlayerTransport {
  return {
    paused: false,
    muted: false,
    volume: 1,
    togglePlay: vi.fn(),
    toggleMute: vi.fn(),
    setVolume: vi.fn(),
    timeline: null,
    timeText: null,
    skip,
    rate: null,
    pictureInPicture: null,
  };
}

function key(k: string, target: Element = document.createElement('div')) {
  const preventDefault = vi.fn();
  return { event: { key: k, target, altKey: false, ctrlKey: false, metaKey: false, preventDefault } as unknown as KeyboardEvent<HTMLElement>, preventDefault };
}

function setup(overrides: Partial<StageControlsOptions> = {}) {
  const options: StageControlsOptions = {
    transport: transport(vi.fn()),
    mode: 'page',
    setMode: vi.fn(),
    queueOpen: false,
    setQueueOpen: vi.fn(),
    ...overrides,
  };
  const hook = renderHook((props: StageControlsOptions) => useStageControls(props), { initialProps: options });
  const press = (k: string, target?: Element) => {
    const { event, preventDefault } = key(k, target);
    act(() => {
      hook.result.current.onKeyDown(event);
    });
    return preventDefault;
  };
  return { options, hook, press };
}

describe('useStageControls', () => {
  it('space and k toggle play, m mutes, f requests fullscreen', () => {
    const { options, press } = setup();
    press(' ');
    press('k');
    expect(options.transport.togglePlay).toHaveBeenCalledTimes(2);
    press('m');
    expect(options.transport.toggleMute).toHaveBeenCalledTimes(1);
    press('f');
    expect(options.setMode).toHaveBeenCalledWith('fullscreen');
  });

  it('arrows skip 10 s only when the transport can skip', () => {
    const skip = vi.fn();
    const { press } = setup({ transport: transport(skip) });
    press('ArrowLeft');
    press('ArrowRight');
    expect(skip.mock.calls).toEqual([[-10], [10]]);

    const withoutSkip = setup({ transport: transport(null) });
    expect(withoutSkip.press('ArrowLeft')).not.toHaveBeenCalled();
  });

  it('keys on elements with their own key handling are ignored', () => {
    const { options, press } = setup();
    for (const tag of ['button', 'input', 'select', 'textarea', 'a']) press(' ', document.createElement(tag));
    expect(options.transport.togglePlay).not.toHaveBeenCalled();
  });

  it('Esc closes the queue first, then leaves the window view; in fullscreen it is left to the browser', () => {
    const setMode = vi.fn();
    const setQueueOpen = vi.fn();
    const { hook, press, options } = setup({ mode: 'window', queueOpen: true, setMode, setQueueOpen });
    press('Escape', document.createElement('button'));
    expect(setQueueOpen).toHaveBeenCalledWith(false);
    expect(setMode).not.toHaveBeenCalled();
    hook.rerender({ ...options, queueOpen: false });
    press('Escape');
    expect(setMode).toHaveBeenCalledWith('page');

    hook.rerender({ ...options, mode: 'fullscreen', queueOpen: true });
    expect(press('Escape')).not.toHaveBeenCalled();
    expect(setQueueOpen).toHaveBeenCalledTimes(1);
    expect(setMode).toHaveBeenCalledTimes(1);
  });

  it('extraKeys run their handler and follow the own-key rule', () => {
    const up = vi.fn();
    const { press } = setup({ extraKeys: { ArrowUp: up } });
    expect(press('ArrowUp')).toHaveBeenCalled();
    press('ArrowUp', document.createElement('input'));
    expect(up).toHaveBeenCalledTimes(1);
  });

  it('click toggles play, double click toggles fullscreen', () => {
    const { hook, options } = setup({ mode: 'fullscreen' });
    hook.result.current.onPictureClick();
    expect(options.transport.togglePlay).toHaveBeenCalledTimes(1);
    hook.result.current.onPictureDoubleClick();
    expect(options.setMode).toHaveBeenCalledWith('page');
  });

  it('goes idle idleMs after mount without any movement', () => {
    vi.useFakeTimers();
    const { hook } = setup();
    act(() => {
      vi.advanceTimersByTime(idleMs - 1);
    });
    expect(hook.result.current.active).toBe(true);
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(hook.result.current.active).toBe(false);
  });

  it('goes idle after idleMs without movement, but not while the queue is open', () => {
    vi.useFakeTimers();
    const { hook, options } = setup();
    act(() => {
      hook.result.current.wake();
      vi.advanceTimersByTime(idleMs - 1);
    });
    expect(hook.result.current.active).toBe(true);
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(hook.result.current.active).toBe(false);

    hook.rerender({ ...options, queueOpen: true });
    expect(hook.result.current.active).toBe(true);
    act(() => {
      hook.result.current.wake();
      vi.advanceTimersByTime(idleMs * 2);
    });
    expect(hook.result.current.active).toBe(true);
  });
});
