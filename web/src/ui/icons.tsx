/** Pfade der Symbole (24er Raster, Strich) für Knöpfe ohne Text. */
export const iconPaths = {
  check: 'M5 12.5l4.5 4.5L19 7.5',
  cross: 'M6 6l12 12M18 6L6 18',
  heart: 'M12 20s-7.5-4.6-7.5-10.2A4.3 4.3 0 0 1 12 7.2a4.3 4.3 0 0 1 7.5 2.6C19.5 15.4 12 20 12 20z',
  bookmark: 'M6.5 4h11v16L12 16.2 6.5 20z',
  edit: 'M4 20h4L19 9l-4-4L4 16zM13.5 6.5l4 4',
  keep: 'M9 4h6l-1 6 4 3H6l4-3zM12 13v7',
  shield: 'M12 3l7 3v5c0 4.5-3 8-7 10-4-2-7-5.5-7-10V6z',
  previous: 'M15 5l-7 7 7 7',
  next: 'M9 5l7 7-7 7',
  play: 'M8 4.5v15l12-7.5z',
  playlist: 'M3.5 5h13M3.5 10h13M3.5 15h8M17 12.5v7M13.5 16h7',
  grip: 'M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01',
  up: 'M12 19V5M6 11l6-6 6 6',
  down: 'M12 5v14M6 13l6 6 6-6',
  sliders: 'M4 7h9M17 7h3M15 5v4M4 17h3M11 17h9M9 15v4',
} as const;

export function Icon({ d, size = 22, filled = false }: { readonly d: string; readonly size?: number; readonly filled?: boolean }) {
  return (
    <svg aria-hidden="true" width={size} height={size} viewBox="0 0 24 24" fill={filled ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d={d} />
    </svg>
  );
}

/** Name und Tooltip eines Knopfs, der nur ein Symbol zeigt (Klasse `icon-button` in `styles.css`). */
export function iconLabel(label: string) {
  return { 'aria-label': label, 'data-tip': label } as const;
}
