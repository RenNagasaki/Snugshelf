import { Link } from '@tanstack/react-router';
import { useEffect } from 'react';
import type { SidebarLink } from '../ui/sidebar/order';
import { hasLibraryPage, libraryHome, useLibraries, useLibraryTypes } from '../ui/libraries';
import { browserStorage } from '../ui/storage';

const idsKey = 'snugshelf-library-ids';
const maxRememberedLibraries = 50;

/**
 * Libraries shown at the last load, so the sidebar reserves their places while loading (D128, CLS) at the place the
 * saved sidebar order gives them (D150).
 */
export function readLibraryIds(storage: Pick<Storage, 'getItem'> | null = browserStorage()): string[] {
  try {
    const value: unknown = JSON.parse(storage?.getItem(idsKey) ?? '[]');
    return Array.isArray(value) ? value.filter((id): id is string => typeof id === 'string' && id !== '').slice(0, maxRememberedLibraries) : [];
  } catch {
    return [];
  }
}

export function rememberLibraryIds(ids: readonly string[], storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(idsKey, JSON.stringify(ids.slice(0, maxRememberedLibraries)));
  } catch {
    // Private mode or full storage: then without a reservation.
  }
}

export const libraryKey = (id: string) => `library:${id}`;

/**
 * One sidebar link per visible library with a page (`hasLibraryPage`: no clips, no type this WebUI does not draw),
 * libraries being deleted not; placeholders while loading.
 */
export function useLibraryLinks(): SidebarLink[] {
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const visible = types.isPending ? undefined : libraries.data?.filter((l) => l.deletingAt === null && hasLibraryPage(l, types.data));
  const ids = visible?.map((l) => l.id).join('\n');
  useEffect(() => {
    if (ids !== undefined) rememberLibraryIds(ids === '' ? [] : ids.split('\n'));
  }, [ids]);
  if (visible === undefined) {
    return (libraries.isPending || types.isPending ? readLibraryIds() : []).map((id) => ({
      key: libraryKey(id),
      label: '',
      placeholder: true,
      link: <span className="sidebar-slot" aria-hidden="true" />,
    }));
  }
  return visible.map((l) => ({
    key: libraryKey(l.id),
    label: l.name,
    link: <LibraryLink library={l} />,
  }));
}

function LibraryLink({ library }: { readonly library: { readonly id: string; readonly name: string; readonly type: string } }) {
  const home = libraryHome(library);
  return home.to === '/youtube/$libraryId' ? (
    <Link to={home.to} params={home.params}>
      {library.name}
    </Link>
  ) : (
    <Link to={home.to} params={home.params} search={{}}>
      {library.name}
    </Link>
  );
}
