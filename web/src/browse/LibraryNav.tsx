import { Link } from '@tanstack/react-router';
import { useLibraries } from '../ui/libraries';

/** Je sichtbarer Bibliothek ein Link in der Gruppe „Regale“ der Seitenleiste, Bibliotheken im Löschen nicht. */
export function LibraryNav() {
  const libraries = useLibraries();
  return (libraries.data ?? [])
    .filter((l) => l.deletingAt === null)
    .map((l) => (
      <Link key={l.id} to="/library/$id" params={{ id: l.id }} search={{}}>
        {l.name}
      </Link>
    ));
}
