import { useCallback, useEffect, useRef, useState } from 'react';

/** Stillstand beim Ziehen, nach dem schon vor dem Loslassen gesprungen wird. */
export const scrubSettleMs = 300;

export interface Scrub {
  /** Gezogene Position, solange gezogen wird, sonst `null` (dann gilt die Zeit des Videos). */
  readonly value: number | null;
  /** Zeiger auf der Zeitleiste gedrückt. */
  readonly start: () => void;
  /** Neuer Wert der Zeitleiste: beim Ziehen nur anzeigen, sonst (Tastatur) sofort springen. */
  readonly change: (seconds: number) => void;
}

/**
 * Ziehen auf der Zeitleiste ohne Sprung pro Pixel: gesprungen wird beim Loslassen und nach `settleMs` Stillstand.
 * Jeder Sprung lädt bei HLS neue Segmente, viele Sprünge hintereinander lassen den Regler stocken.
 */
export function useScrub(commit: (seconds: number) => void, settleMs = scrubSettleMs): Scrub {
  const [value, setValue] = useState<number | null>(null);
  const [dragging, setDragging] = useState(false);
  const draggingNow = useRef(false);
  const latest = useRef<number | null>(null);
  const committed = useRef<number | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const commitRef = useRef(commit);

  useEffect(() => {
    commitRef.current = commit;
  }, [commit]);

  const clearTimer = useCallback(() => {
    if (timer.current !== null) clearTimeout(timer.current);
    timer.current = null;
  }, []);

  const flush = useCallback(() => {
    const target = latest.current;
    if (target === null || target === committed.current) return;
    committed.current = target;
    commitRef.current(target);
  }, []);

  useEffect(() => {
    if (!dragging) return;
    const end = () => {
      clearTimer();
      flush();
      latest.current = null;
      committed.current = null;
      draggingNow.current = false;
      setDragging(false);
      setValue(null);
    };
    window.addEventListener('pointerup', end);
    window.addEventListener('pointercancel', end);
    return () => {
      window.removeEventListener('pointerup', end);
      window.removeEventListener('pointercancel', end);
    };
  }, [dragging, clearTimer, flush]);

  useEffect(() => clearTimer, [clearTimer]);

  const start = useCallback(() => {
    latest.current = null;
    committed.current = null;
    draggingNow.current = true;
    setDragging(true);
  }, []);

  const change = useCallback(
    (seconds: number) => {
      if (!draggingNow.current) {
        commitRef.current(seconds);
        return;
      }
      latest.current = seconds;
      setValue(seconds);
      clearTimer();
      timer.current = setTimeout(() => {
        timer.current = null;
        flush();
      }, settleMs);
    },
    [clearTimer, flush, settleMs],
  );

  return { value, start, change };
}
