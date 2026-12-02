import { Link } from '@tanstack/react-router';
import { useEffect } from 'react';
import { isBrowsableLibrary, useLibraries } from '../ui/libraries';
import { browserStorage } from './home';

const countKey = 'snugshelf-library-count';
const maxRememberedLibraries = 50;

/** Zahl der Regale beim letzten Laden, damit die Seitenleiste ihren Platz reserviert (D128, CLS). */
export function readLibraryCount(storage: Pick<Storage, 'getItem'> | null = browserStorage()): number {
  try {
    const value = Number(storage?.getItem(countKey) ?? 0);
    return Number.isInteger(value) && value > 0 ? Math.min(value, maxRememberedLibraries) : 0;
  } catch {
    return 0;
  }
}

export function rememberLibraryCount(count: number, storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(countKey, String(count));
  } catch {
    // Privater Modus oder voller Speicher: dann ohne Reservierung.
  }
}

/** Je sichtbarer Bibliothek ein Link in der Gruppe „Regale“ der Seitenleiste, Bibliotheken im Löschen nicht. */
export function LibraryNav() {
  const libraries = useLibraries();
  const visible = libraries.data?.filter((l) => l.deletingAt === null && isBrowsableLibrary(l));
  const count = visible?.length;
  useEffect(() => {
    if (count !== undefined) rememberLibraryCount(count);
  }, [count]);
  if (visible === undefined) {
    return Array.from({ length: libraries.isPending ? readLibraryCount() : 0 }, (_, i) => (
      <span key={i} className="sidebar-slot" aria-hidden="true" />
    ));
  }
  return visible.map((l) => (
    <Link key={l.id} to="/library/$id" params={{ id: l.id }} search={{}}>
      {l.name}
    </Link>
  ));
}
