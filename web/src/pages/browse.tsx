import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { HomeHubs } from '../browse/HomeHubs';
import { LibraryGrid } from '../browse/LibraryGrid';
import type { GridSearch } from '../browse/gridState';
import { ErrorText } from '../ui/forms';
import { itemKeys } from '../ui/items';
import { useLibraries } from '../ui/libraries';
import { useMe } from '../ui/me';
import '../browse/browse.css';

/**
 * Startseite (Plan `m2-browse`): Hubs aus `GET /home` als Reihen, darunter die sichtbaren Bibliotheken als Einstieg ins
 * Raster. Admins sehen auch Bibliotheken im Löschen nicht als Einstieg.
 */
export function BrowseHomePage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const me = useMe();
  const libraries = useLibraries();
  const home = useQuery({ queryKey: itemKeys.home(), queryFn: async () => unwrap(await api.GET('/api/v1/home')) });
  const visible = (libraries.data ?? []).filter((l) => l.deletingAt === null);
  const names = new Map(visible.map((l) => [l.id, l.name]));
  return (
    <section className="home">
      <h2>{t('home.welcome', { name: me.data?.name ?? '' })}</h2>
      {libraries.isSuccess && visible.length === 0 && <p>{t('home.empty')}</p>}
      {visible.length > 0 && (
        <nav aria-label={t('home.libraries')} className="home-libraries">
          <ul>
            {visible.map((l) => (
              <li key={l.id}>
                <Link to="/library/$id" params={{ id: l.id }} search={{}}>
                  {l.name}
                </Link>
              </li>
            ))}
          </ul>
        </nav>
      )}
      {home.isError && <ErrorText error={home.error} />}
      {home.isSuccess && <HomeHubs hubs={home.data.hubs} libraries={names} />}
    </section>
  );
}

/** Raster einer Bibliothek (`/library/$id`). */
export function LibraryPage({ id, search }: { readonly id: string; readonly search: GridSearch }) {
  return <LibraryGrid libraryId={id} search={search} />;
}
