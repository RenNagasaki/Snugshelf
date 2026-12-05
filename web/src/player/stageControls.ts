import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { seekStep, type PlayerTransport } from './transport';
import type { ViewMode } from './viewMode';

export const idleMs = 3000;

/** Elements that handle their own keys; player shortcuts ignore key events from them. */
export const ownKeyTargets: ReadonlySet<string> = new Set(['INPUT', 'SELECT', 'TEXTAREA', 'BUTTON', 'A']);

export interface StageControlsOptions {
  readonly transport: PlayerTransport;
  readonly mode: ViewMode;
  readonly setMode: (mode: ViewMode) => void;
  readonly queueOpen: boolean;
  readonly setQueueOpen: (open: boolean) => void;
  /** Additional keys of one player (e.g. channel up/down); they follow the same `ownKeyTargets` rule. */
  readonly extraKeys?: Readonly<Record<string, () => void>>;
  readonly idleMs?: number;
}

export interface StageControls {
  /** Controls shown; false after `idleMs` without movement, never while the queue is open. */
  readonly active: boolean;
  readonly wake: () => void;
  readonly onKeyDown: (e: KeyboardEvent<HTMLElement>) => void;
  readonly onPictureClick: () => void;
  readonly onPictureDoubleClick: () => void;
}

/** Stage behaviour shared by both players: idle timer, keys, Esc order, click and double click on the picture. */
export function useStageControls({ transport, mode, setMode, queueOpen, setQueueOpen, extraKeys, idleMs: idle = idleMs }: StageControlsOptions): StageControls {
  const [awake, setAwake] = useState(true);
  const timer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);

  useEffect(
    () => () => {
      clearTimeout(timer.current);
    },
    [],
  );

  // The page-view stage is too small for the overlay; the queue card stands next to it instead.
  useEffect(() => {
    if (mode === 'page') setQueueOpen(false);
  }, [mode, setQueueOpen]);

  const armIdle = useCallback(() => {
    clearTimeout(timer.current);
    timer.current = setTimeout(() => {
      setAwake(false);
    }, idle);
  }, [idle]);

  const wake = useCallback(() => {
    setAwake(true);
    armIdle();
  }, [armIdle]);

  useEffect(armIdle, [armIdle]);

  const toggleFullscreen = useCallback(() => {
    setMode(mode === 'fullscreen' ? 'page' : 'fullscreen');
  }, [mode, setMode]);

  const onKeyDown = (e: KeyboardEvent<HTMLElement>) => {
    wake();
    if (e.altKey || e.ctrlKey || e.metaKey) return;
    if (e.key === 'Escape') {
      // In browser fullscreen the browser handles Esc itself and leaves fullscreen.
      if (mode === 'fullscreen') return;
      if (queueOpen) setQueueOpen(false);
      else if (mode === 'window') setMode('page');
      else return;
      e.preventDefault();
      return;
    }
    if (e.target instanceof HTMLElement && ownKeyTargets.has(e.target.tagName)) return;
    const extra = extraKeys?.[e.key];
    if (extra !== undefined) {
      extra();
      e.preventDefault();
      return;
    }
    switch (e.key) {
      case ' ':
      case 'k':
        transport.togglePlay();
        break;
      case 'ArrowLeft':
      case 'ArrowRight':
        if (transport.skip === null) return;
        transport.skip(e.key === 'ArrowLeft' ? -seekStep : seekStep);
        break;
      case 'm':
        transport.toggleMute();
        break;
      case 'f':
        toggleFullscreen();
        break;
      default:
        return;
    }
    e.preventDefault();
  };

  return {
    active: awake || queueOpen,
    wake,
    onKeyDown,
    onPictureClick: transport.togglePlay,
    onPictureDoubleClick: toggleFullscreen,
  };
}
