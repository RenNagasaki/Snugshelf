import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { KeyboardEvent, ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { discoverLibraryType } from '../discover/discover';
import { OnlyInApp } from '../ui/OnlyInApp';
import { isDrawableLibrary, libraryQuery, useLibraryTypes, type LibraryTypeView, type LibraryView } from '../ui/libraries';
import './library.css';

export type LibraryTab = 'start' | 'browse' | 'shelf' | 'collections' | 'genres';

const tabPaths = {
  start: '/library/$id',
  browse: '/library/$id/browse',
  shelf: '/library/$id/shelf',
  collections: '/library/$id/collections',
  genres: '/library/$id/genres',
} as const;

/** Tabs of a library (D155): Stoebern only where the library type has a Discover area (movies and shows). */
export function libraryTabs(type: LibraryTypeView | undefined): LibraryTab[] {
  const discover = discoverLibraryType(type?.contentKind) !== null;
  return discover ? ['start', 'browse', 'shelf', 'collections', 'genres'] : ['start', 'shelf', 'collections', 'genres'];
}

/** Arrow keys, Home and End move the focus between the tab links; Tab leaves the bar as usual. */
export function tabKeyTarget(key: string, index: number, count: number): number | null {
  if (count === 0) return null;
  if (key === 'ArrowRight') return (index + 1) % count;
  if (key === 'ArrowLeft') return (index - 1 + count) % count;
  if (key === 'Home') return 0;
  if (key === 'End') return count - 1;
  return null;
}

function moveFocus(event: KeyboardEvent<HTMLElement>) {
  const links = [...event.currentTarget.querySelectorAll<HTMLAnchorElement>('a')];
  const index = links.findIndex((a) => a === document.activeElement);
  if (index < 0) return;
  const next = tabKeyTarget(event.key, index, links.length);
  if (next === null) return;
  event.preventDefault();
  links[next]?.focus();
}

/** Tab bar of links; the active tab is the URL, the router marks its link with `aria-current="page"`. */
export function LibraryTabBar({ library }: { readonly library: Pick<LibraryView, 'id' | 'name' | 'type'> }) {
  const { t } = useTranslation();
  const types = useLibraryTypes();
  return (
    <nav className="library-tabs" aria-label={t('library.tabsLabel', { library: library.name })} onKeyDown={moveFocus}>
      <ul>
        {libraryTabs(types.data?.get(library.type)).map((tab) => (
          <li key={tab}>
            <Link to={tabPaths[tab]} params={{ id: library.id }} activeOptions={{ exact: true, includeSearch: false }}>
              {t(`library.tabs.${tab}`)}
            </Link>
          </li>
        ))}
      </ul>
    </nav>
  );
}

/** Frame of every library tab: library name, tab bar, then the tab; a library this WebUI does not draw shows the app hint. */
export function LibraryFrame({
  id,
  children,
}: {
  readonly id: string;
  readonly children: (library: LibraryView) => ReactNode;
}) {
  const { api } = useServices();
  const library = useQuery(libraryQuery(api, id));
  if (library.isError) return <ErrorText error={library.error} />;
  if (library.data === undefined) return <p className="sr-only" role="status" />;
  if (!isDrawableLibrary(library.data)) return <OnlyInApp title={library.data.name} subject="library" />;
  return (
    <div className="library-page">
      <PageHeader title={library.data.name} />
      <LibraryTabBar library={library.data} />
      {children(library.data)}
    </div>
  );
}
