import { useTranslation } from 'react-i18next';
import { useLibraryPeople, type SmartCollectionFilter } from './api';

/** The saved filter of a smart collection as a list: genre, years, resolution, people with role. */
export function FilterSummary({ filter, libraryId }: { readonly filter: SmartCollectionFilter; readonly libraryId: string | null }) {
  const { t } = useTranslation();
  const ids = filter.personIds ?? [];
  const people = useLibraryPeople(libraryId ?? '', { ids: libraryId === null ? [] : ids });
  const names = ids.map((id) => people.data?.find((p) => p.id === id)?.name ?? t('collections.person.unknown'));
  const from = filter.yearFrom ?? null;
  const to = filter.yearTo ?? null;
  return (
    <ul className="collection-filter" aria-label={t('collections.filter.label')}>
      {filter.genre != null && <li>{t('collections.filter.genre', { genre: filter.genre })}</li>}
      {(from !== null || to !== null) && (
        <li>
          {from !== null && to !== null
            ? t('collections.filter.years', { from: String(from), to: String(to) })
            : from !== null
              ? t('collections.filter.yearsFrom', { from: String(from) })
              : t('collections.filter.yearsTo', { to: String(to) })}
        </li>
      )}
      {filter.resolution != null && <li>{t('collections.filter.resolution', { resolution: t(`browse.grid.resolutions.${filter.resolution}`) })}</li>}
      {names.length > 0 && (
        <li>
          {t(filter.role === 'director' ? 'collections.filter.directors' : filter.role === 'cast' ? 'collections.filter.cast' : 'collections.filter.people', {
            names: names.join(', '),
          })}
        </li>
      )}
    </ul>
  );
}
