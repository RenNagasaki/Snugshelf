import { useEffect, useState, type RefObject } from 'react';

export type RowScroll = { readonly back: boolean; readonly forward: boolean };

const none: RowScroll = { back: false, forward: false };

/** Kann die Reihe noch zurück oder weiter? Ein Pixel Spiel, weil Browser `scrollLeft` bei Zoom gebrochen melden. */
export function rowScrollState(scrollLeft: number, scrollWidth: number, clientWidth: number): RowScroll {
  if (scrollWidth - clientWidth <= 1) return none;
  return { back: scrollLeft > 1, forward: scrollLeft + clientWidth < scrollWidth - 1 };
}

/** Schrittweite eines Klicks: knapp eine sichtbare Breite, damit die letzte Karte als Anschluss stehen bleibt. */
export function rowScrollStep(clientWidth: number): number {
  return Math.max(1, Math.round(clientWidth * 0.85));
}

/** Zustand und Blättern einer seitlich scrollenden Reihe (Knöpfe nur, wenn sie überläuft). */
export function useRowScroll(row: RefObject<HTMLElement | null>, itemCount: number) {
  const [state, setState] = useState<RowScroll>(none);
  useEffect(() => {
    const element = row.current;
    if (element === null) return;
    const update = () => {
      setState(rowScrollState(element.scrollLeft, element.scrollWidth, element.clientWidth));
    };
    // Nach dem Layout messen: neue Karten ändern scrollWidth, nicht die Größe der Reihe (kein ResizeObserver-Aufruf).
    const frame = requestAnimationFrame(update);
    element.addEventListener('scroll', update, { passive: true });
    const observer = typeof ResizeObserver === 'undefined' ? null : new ResizeObserver(update);
    observer?.observe(element);
    return () => {
      cancelAnimationFrame(frame);
      element.removeEventListener('scroll', update);
      observer?.disconnect();
    };
  }, [row, itemCount]);
  const scroll = (direction: 1 | -1) => {
    const element = row.current;
    if (element === null) return;
    const reduced = typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    element.scrollBy({ left: direction * rowScrollStep(element.clientWidth), behavior: reduced ? 'auto' : 'smooth' });
  };
  return { ...state, scroll };
}
