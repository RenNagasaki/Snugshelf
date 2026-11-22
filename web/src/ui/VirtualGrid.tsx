import { useWindowVirtualizer } from '@tanstack/react-virtual';
import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import './media.css';

/** Spalten für eine Breite: so viele wie mit `minColumnWidth` und `gap` passen, mindestens eine. */
export function gridColumns(width: number, minColumnWidth: number, gap: number): number {
  if (!(width > 0)) return 1;
  return Math.max(1, Math.floor((width + gap) / (minColumnWidth + gap)));
}

/** Teilt die Einträge in Zeilen zu `columns`. */
export function gridRows<T>(items: readonly T[], columns: number): T[][] {
  const rows: T[][] = [];
  for (let i = 0; i < items.length; i += columns) rows.push(items.slice(i, i + columns));
  return rows;
}

export interface VirtualGridProps<T> {
  readonly items: readonly T[];
  readonly getKey: (item: T) => string;
  readonly renderItem: (item: T) => ReactNode;
  /** Beschriftung der Liste für Screenreader. */
  readonly label: string;
  /** Mindestbreite einer Spalte in px (Standard 160, passt zu Poster-Breite 160/320). */
  readonly minColumnWidth?: number;
  /** Abstand in px, gleich `--grid-gap` in `media.css`. */
  readonly gap?: number;
  /** Geschätzte Zeilenhöhe in px, gemessen wird danach je Zeile. */
  readonly estimateRowHeight?: number;
  /** Wird gerufen, wenn die letzten Zeilen sichtbar werden (nächste Seite laden). */
  readonly onEndReached?: () => void;
  /** Breite vor der ersten Messung (Tests ohne Layout). */
  readonly initialWidth?: number;
}

/**
 * Virtualisiertes Raster über dem Seiten-Scroll (`@tanstack/react-virtual`, ROADMAP M2 „0c WebUI“): rendert nur die
 * sichtbaren Zeilen, Spalten aus der Breite. Lage und Höhe setzt es per CSSOM (`element.style`), das erlaubt die CSP
 * `style-src 'self'` im Gegensatz zu `style`-Attributen im HTML.
 */
export function VirtualGrid<T>({
  items,
  getKey,
  renderItem,
  label,
  minColumnWidth = 160,
  gap = 16,
  estimateRowHeight = 320,
  onEndReached,
  initialWidth = 0,
}: VirtualGridProps<T>) {
  const container = useRef<HTMLDivElement>(null);
  const [width, setWidth] = useState(initialWidth);
  const [offset, setOffset] = useState(0);

  useLayoutEffect(() => {
    const el = container.current;
    if (el === null) return;
    const measure = () => {
      const rect = el.getBoundingClientRect();
      if (rect.width > 0) setWidth(rect.width);
      setOffset(rect.top + window.scrollY);
    };
    measure();
    if (typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(measure);
    observer.observe(el);
    return () => {
      observer.disconnect();
    };
  }, []);

  const columns = gridColumns(width, minColumnWidth, gap);
  const rows = gridRows(items, columns);
  const virtualizer = useWindowVirtualizer({
    count: rows.length,
    estimateSize: () => estimateRowHeight,
    // Eine Zeile ohne Layout (versteckt, jsdom) misst 0 und zöge sonst alle Zeilen ins Bild.
    measureElement: (element) => {
      const height = element.getBoundingClientRect().height;
      return height > 0 ? height : estimateRowHeight;
    },
    overscan: 3,
    gap,
    scrollMargin: offset,
    initialRect: { width: width, height: typeof window === 'undefined' ? 800 : window.innerHeight || 800 },
  });
  const virtualRows = virtualizer.getVirtualItems();
  const lastIndex = virtualRows.at(-1)?.index ?? -1;

  useEffect(() => {
    if (onEndReached !== undefined && rows.length > 0 && lastIndex >= rows.length - 2) onEndReached();
  }, [lastIndex, rows.length, onEndReached]);

  useLayoutEffect(() => {
    const el = container.current;
    if (el === null) return;
    el.style.height = `${String(virtualizer.getTotalSize())}px`;
    el.style.setProperty('--grid-columns', String(columns));
  });

  return (
    <div ref={container} className="vgrid" role="list" aria-label={label}>
      {virtualRows.map((row) => {
        const cells = rows[row.index] ?? [];
        return (
          <div
            key={row.key}
            data-index={row.index}
            className="vgrid-row"
            role="presentation"
            ref={(node) => {
              if (node === null) return;
              node.style.transform = `translateY(${String(row.start - virtualizer.options.scrollMargin)}px)`;
              virtualizer.measureElement(node);
            }}
          >
            {cells.map((item, i) => (
              <div key={getKey(item)} role="listitem" aria-setsize={items.length} aria-posinset={row.index * columns + i + 1}>
                {renderItem(item)}
              </div>
            ))}
          </div>
        );
      })}
    </div>
  );
}
