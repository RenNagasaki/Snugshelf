import { useCallback, useEffect, useRef, useState, type RefObject } from 'react';

/** Ansicht des Players: in der Seite, über das ganze Browserfenster, echtes Vollbild (Fullscreen API). */
export type ViewMode = 'page' | 'window' | 'fullscreen';

export const viewModes: readonly ViewMode[] = ['page', 'window', 'fullscreen'];

/** iOS Safari kennt kein Element-Vollbild, nur das native Vollbild des `<video>`. */
type WebkitVideo = HTMLVideoElement & { webkitEnterFullscreen?: () => void };

const windowOpenClass = 'player-window-open';

/**
 * Wechsel der Ansicht. Verlässt der Browser das Vollbild selbst (Esc), kehrt der Player in die Ansicht davor zurück.
 * Im Browser-Vollbild scrollt die Seite darunter nicht (Klasse an `<html>`).
 */
export function useViewMode(stage: RefObject<HTMLElement | null>, video: RefObject<HTMLVideoElement | null>) {
  const [mode, setModeState] = useState<ViewMode>('page');
  // Refs, not state: the browser may leave fullscreen before React re-rendered and re-ran the effects.
  const before = useRef<Exclude<ViewMode, 'fullscreen'>>('page');
  const inFullscreen = useRef(false);

  useEffect(() => {
    const onChange = () => {
      if (document.fullscreenElement !== null || !inFullscreen.current) return;
      inFullscreen.current = false;
      setModeState(before.current);
    };
    document.addEventListener('fullscreenchange', onChange);
    return () => {
      document.removeEventListener('fullscreenchange', onChange);
    };
  }, []);

  useEffect(() => {
    const root = document.documentElement;
    root.classList.toggle(windowOpenClass, mode === 'window');
    return () => {
      root.classList.remove(windowOpenClass);
    };
  }, [mode]);

  useEffect(
    () => () => {
      if (document.fullscreenElement !== null && document.fullscreenElement === stage.current) void document.exitFullscreen().catch(() => undefined);
    },
    [stage],
  );

  const setMode = useCallback(
    (next: ViewMode) => {
      if (next === mode) return;
      if (next === 'fullscreen') {
        const element = stage.current;
        if (element !== null && typeof element.requestFullscreen === 'function') {
          if (mode !== 'fullscreen') before.current = mode;
          element.requestFullscreen().then(
            () => {
              if (document.fullscreenElement !== element) return;
              inFullscreen.current = true;
              setModeState('fullscreen');
            },
            () => undefined,
          );
        } else {
          const native: WebkitVideo | null = video.current;
          native?.webkitEnterFullscreen?.();
        }
        return;
      }
      if (mode === 'fullscreen' && document.fullscreenElement !== null) void document.exitFullscreen().catch(() => undefined);
      inFullscreen.current = false;
      setModeState(next);
    },
    [mode, stage, video],
  );

  return { mode, setMode };
}
