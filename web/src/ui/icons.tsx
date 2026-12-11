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
  trash: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13M10 11v5M14 11v5',
  plus: 'M12 5v14M5 12h14',
  refresh: 'M20 4v6h-6M19.4 15a8 8 0 1 1-1.9-8.3L20 10',
  lock: 'M6 11h12v9H6zM8.5 11V8a3.5 3.5 0 0 1 7 0v3',
  unlock: 'M6 11h12v9H6zM8.5 11V8a3.5 3.5 0 0 1 6.8-1.2',
  restore: 'M9 14L4 9l5-5M4 9h10.5a5.5 5.5 0 0 1 0 11H11',
  download: 'M12 4v11M7 10l5 5 5-5M5 20h14',
  copy: 'M9 9h11v11H9zM15 9V4H4v11h5',
  pause: 'M9 5v14M15 5v14',
  stop: 'M6 6h12v12H6z',
  chevronDown: 'M6 9l6 6 6-6',
  chevronUp: 'M6 15l6-6 6 6',
  menu: 'M4 7h16M4 12h16M4 17h16',
  calendar: 'M4 6h16v14H4zM4 10h16M8 3v4M16 3v4',
  details: 'M13 4h7v7M20 4l-9 9M18 14v6H4V6h6',
  shuffle: 'M4 7h3.5c4.5 0 5.5 10 10 10H20M4 17h3.5c1.6 0 2.7-1.3 3.6-3M14 9.5C14.8 8 15.9 7 17.5 7H20M17 4l3 3-3 3M17 14l3 3-3 3',
} as const;

export type IconName = keyof typeof iconPaths;

export function Icon({ d, size = 22, filled = false }: { readonly d: string; readonly size?: number; readonly filled?: boolean }) {
  return (
    <svg aria-hidden="true" width={size} height={size} viewBox="0 0 24 24" fill={filled ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d={d} />
    </svg>
  );
}

