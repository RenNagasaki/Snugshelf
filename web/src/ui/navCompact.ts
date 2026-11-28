import { createContext, useContext, useLayoutEffect, useRef, useState } from 'react';

/**
 * Hauptnavigation, die nicht umbricht: Passt die Pille nicht mehr neben Marke und Werkzeuge, fassen Einträge mit
 * mehreren Links (z. B. je Bibliothek) sich zu einem Aufklappmenü zusammen (`compact`). Erst wenn auch das nicht
 * reicht (Telefon), bekommt die Pille eine eigene Zeile (`stacked`).
 */
export const NavCompactContext = createContext(false);

export function useNavIsCompact(): boolean {
  return useContext(NavCompactContext);
}

export interface NavFit {
  readonly level: 'expanded' | 'compact' | 'stacked';
  /** Breite der Kopfzeile, ab der die nächst breitere Stufe passt (gemessen beim Wechsel, die schmalere Stufe ist kürzer). */
  readonly expandAt: number | null;
  readonly unstackAt: number | null;
}

export const initialNavFit: NavFit = { level: 'expanded', expandAt: null, unstackAt: null };

/** `overflow` = Breite der Pille minus Platz daneben (nur in einer Zeile aussagekräftig), `width` = Kopfzeile. */
export function nextNavFit(state: NavFit, overflow: number, width: number): NavFit {
  if (state.level === 'stacked') {
    return state.unstackAt !== null && width >= state.unstackAt ? { level: 'compact', expandAt: state.expandAt, unstackAt: null } : state;
  }
  if (overflow > 0) {
    return state.level === 'expanded'
      ? { level: 'compact', expandAt: width + overflow, unstackAt: null }
      : { level: 'stacked', expandAt: state.expandAt, unstackAt: width + overflow };
  }
  if (state.level === 'compact' && state.expandAt !== null && width >= state.expandAt) return initialNavFit;
  return state;
}

/** Misst vor dem Zeichnen und bei jeder Größenänderung von Kopfzeile, Platz der Pille (`slot`) und Pille (`nav`). */
export function useNavFit(hasNav: boolean) {
  const [state, setState] = useState<NavFit>(initialNavFit);
  const headerRef = useRef<HTMLElement>(null);
  const slotRef = useRef<HTMLDivElement>(null);
  const navRef = useRef<HTMLElement>(null);
  useLayoutEffect(() => {
    const headerEl = headerRef.current;
    const slotEl = slotRef.current;
    const navEl = navRef.current;
    if (!hasNav || headerEl === null || slotEl === null || navEl === null) return;
    const measure = () => {
      setState((s) => nextNavFit(s, navEl.offsetWidth - slotEl.clientWidth, headerEl.clientWidth));
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    for (const el of [headerEl, slotEl, navEl]) observer.observe(el);
    return () => {
      observer.disconnect();
    };
  }, [hasNav]);
  return { level: state.level, headerRef, slotRef, navRef };
}
