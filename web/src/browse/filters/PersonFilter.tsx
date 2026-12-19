import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useLibraryPeople } from '../../collections/api';
import { useDebounced } from '../../ui/debounce';
import { ErrorText } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { maxPersonFilters, personRoles, updateGridSearch, type GridSearch } from '../gridState';

/**
 * Person filter of the grid (D155): search people of the library (`GET /libraries/{id}/people`), chosen people as chips,
 * role cast or director. Several people narrow the grid to titles with all of them.
 */
export function PersonFilter({
  libraryId,
  search,
  onChange,
}: {
  readonly libraryId: string;
  readonly search: GridSearch;
  readonly onChange: (next: GridSearch) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const [text, setText] = useState('');
  const term = useDebounced(text, 250);
  const chosen = search.personId ?? [];
  const role = search.role;
  const hits = useLibraryPeople(libraryId, { query: term, ...(role === undefined ? {} : { role }) });
  const names = useLibraryPeople(libraryId, { ids: chosen });
  const nameOf = (personId: string) => names.data?.find((p) => p.id === personId)?.name ?? t('collections.person.unknown');
  const set = (personId: string[], nextRole = role) => {
    onChange(updateGridSearch(search, { personId: personId.length === 0 ? undefined : personId, role: nextRole }));
  };
  const full = chosen.length >= maxPersonFilters;
  const offered = (hits.data ?? []).filter((p) => !chosen.includes(p.id));
  return (
    <div className="grid-field person-filter">
      <label htmlFor={`${id}-person`}>{t('collections.person.label')}</label>
      <input
        id={`${id}-person`}
        type="search"
        value={text}
        disabled={full}
        placeholder={t('collections.person.placeholder')}
        aria-describedby={full ? `${id}-full` : undefined}
        onChange={(e) => {
          setText(e.target.value);
        }}
      />
      {full && (
        <span id={`${id}-full`} className="person-filter-hint">
          {t('collections.person.full', { count: maxPersonFilters })}
        </span>
      )}
      {text.trim().length >= 2 && offered.length > 0 && (
        <ul className="person-hits" aria-label={t('collections.person.hits')}>
          {offered.map((p) => (
            <li key={p.id}>
              <button
                type="button"
                onClick={() => {
                  setText('');
                  set([...chosen, p.id]);
                }}
              >
                {t('collections.person.pick', { name: p.name, count: Number(p.itemCount) })}
              </button>
            </li>
          ))}
        </ul>
      )}
      {text.trim().length >= 2 && hits.isSuccess && offered.length === 0 && term === text && (
        <span className="person-filter-hint" role="status">
          {t('collections.person.none')}
        </span>
      )}
      <ErrorText error={hits.error} />
      {chosen.length > 0 && (
        <>
          <ul className="person-chips" aria-label={t('collections.person.chosen')}>
            {chosen.map((personId) => (
              <li key={personId} className="person-chip">
                <span>{nameOf(personId)}</span>
                <IconButton
                  icon="cross"
                  size={18}
                  label={t('collections.person.remove', { name: nameOf(personId) })}
                  onClick={() => {
                    set(chosen.filter((c) => c !== personId));
                  }}
                />
              </li>
            ))}
          </ul>
          <label htmlFor={`${id}-role`}>{t('collections.person.role')}</label>
          <select
            id={`${id}-role`}
            value={role ?? ''}
            onChange={(e) => {
              const value = e.target.value;
              set(chosen, personRoles.find((r) => r === value));
            }}
          >
            <option value="">{t('collections.person.roles.any')}</option>
            {personRoles.map((r) => (
              <option key={r} value={r}>
                {t(`collections.person.roles.${r}`)}
              </option>
            ))}
          </select>
        </>
      )}
    </div>
  );
}
