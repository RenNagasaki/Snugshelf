import { Link, useMatchRoute } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useDisclosure } from '../ui/disclosure';
import { useLibraries } from '../ui/libraries';
import { useNavIsCompact } from '../ui/navCompact';

/** Je sichtbarer Bibliothek ein Link der Hauptnavigation, bei Platzmangel zusammengefasst unter „Bibliotheken“. */
export function LibraryNav() {
  const libraries = useLibraries();
  const compact = useNavIsCompact();
  const links = (libraries.data ?? [])
    .filter((l) => l.deletingAt === null)
    .map((l) => (
      <Link key={l.id} to="/library/$id" params={{ id: l.id }} search={{}}>
        {l.name}
      </Link>
    ));
  if (!compact || links.length === 0) return links;
  return <LibraryMenu>{links}</LibraryMenu>;
}

function LibraryMenu({ children }: { readonly children: readonly ReactNode[] }) {
  const { t } = useTranslation();
  const { open, menuId, boxRef, toggleRef, onKeyDown, onToggle, onMenuClick } = useDisclosure();
  const matchRoute = useMatchRoute();
  const inLibrary = matchRoute({ to: '/library/$id', fuzzy: true }) !== false;
  return (
    <div className="nav-menu" ref={boxRef} onKeyDown={onKeyDown}>
      <button
        ref={toggleRef}
        type="button"
        className={inLibrary ? 'pill active' : 'pill'}
        aria-expanded={open}
        aria-controls={menuId}
        onClick={onToggle}
      >
        {t('nav.libraries')}
        <svg aria-hidden="true" width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="currentColor" strokeWidth="1.8">
          <path d="M2.5 4.5 6 8l3.5-3.5" />
        </svg>
      </button>
      <div id={menuId} className="nav-menu-list" hidden={!open} onClick={onMenuClick}>
        {children}
      </div>
    </div>
  );
}
