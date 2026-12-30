import { useMutation, useQueries, useQuery, useQueryClient } from '@tanstack/react-query';
import { PageHeader, Tag } from '../ui/blocks';
import { useCallback, useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type UserView } from '../api/client';
import { isAddonOff } from '../api/problem';
import { useServices } from '../app/context';
import { useArrInstances } from '../integrations/arrInstances';
import { formatDate } from '../ui/format';
import { ErrorText, Field, Notice } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { JobStatus, useJobEvents } from '../ui/jobStatus';
import { languageName, languageOptions } from '../ui/languages';
import { isFinished, type JobView } from '../ui/jobs';
import { useUsers } from '../ui/users';
import {
  ageStages,
  arrCoverageKey,
  countryName,
  countryOptions,
  draftFrom,
  hasEpisodeOrdering,
  hasEpisodeSettings,
  hasLibraryFolders,
  hasMetadataLanguage,
  hasPreviewFrames,
  isFillerLibraryType,
  toggleAccess,
  toLibraryInput,
  type LibraryDraft,
  type LibraryTypes,
  type LibraryTypeView,
  type LibraryView,
  useLibraries,
  useLibraryTypes,
} from '../ui/libraries';
import { hasAnimeSwitch, isAnimeLibrary, withAnime } from '../library/anime';
import { EpisodeOrderingField, ProviderListField } from '../metadata/LibraryProviderFields';
import { useMetadataProviders, type MetadataProviderView } from '../metadata/providers';

/** Land der Altersfreigabe (D66 Punkt 10): Auswahl aus `rating-countries`, bei leerer Liste nur der aktuelle Wert. */
function RatingCountryField({ value, onChange }: { readonly value: string; readonly onChange: (code: string) => void }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const id = useId();
  const countries = useQuery({
    queryKey: ['libraries', 'rating-countries'],
    queryFn: async () => unwrap(await api.GET('/api/v1/libraries/rating-countries')),
  });
  const options = countryOptions(countries.data?.countries.map((c) => c.code) ?? [], value);
  if (options.length === 0) {
    return (
      <div className="field">
        <span>{t('admin.libraries.ratingCountry')}</span>
        <strong>
          {countryName(value, i18n.language)} ({value})
        </strong>
        <p className="hint">{t('admin.libraries.ratingCountryNoTables')}</p>
      </div>
    );
  }
  return (
    <div className="field">
      <label htmlFor={id}>{t('admin.libraries.ratingCountry')}</label>
      <select id={id} value={value} onChange={(e) => { onChange(e.target.value); }}>
        {options.map((o) => (
          <option key={o.code} value={o.code}>
            {countryName(o.code, i18n.language)} ({o.code}){o.supported ? '' : ` – ${t('admin.libraries.ratingCountryUnsupported')}`}
          </option>
        ))}
      </select>
    </div>
  );
}

/**
 * Anlegen und Bearbeiten (Typ nur beim Anlegen, jeder Typ aus `GET /library-types`); welche Felder es gibt, sagen die
 * Fähigkeiten des Typs (D48-Einstellungen nur bei Serien-Typen).
 */
function LibraryForm({
  library,
  types,
  providers,
  onDone,
}: {
  readonly library: LibraryView | undefined;
  readonly types: LibraryTypes;
  readonly providers: readonly MetadataProviderView[] | undefined;
  readonly onDone: (saved: LibraryView | null) => void;
}) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [draft, setDraft] = useState<LibraryDraft>(() => draftFrom(library, types.keys().next().value ?? ''));
  const [anime, setAnime] = useState(() => library !== undefined && isAnimeLibrary(library));
  const ids = { type: useId(), folders: useId(), language: useId(), age: useId(), ageHint: useId(), animeHint: useId() };
  const type = types.get(draft.type);
  const filler = isFillerLibraryType(type);
  const folders = hasLibraryFolders(type);
  const set = (patch: Partial<LibraryDraft>) => {
    setDraft((d) => ({ ...d, ...patch }));
  };
  const save = useMutation({
    mutationFn: async () => {
      const body = withAnime(toLibraryInput(draft, library, type), library, anime, type);
      return library === undefined
        ? unwrap(await api.POST('/api/v1/libraries', { body }))
        : unwrap(await api.PUT('/api/v1/libraries/{id}', { params: { path: { id: library.id } }, body }));
    },
    onSuccess: (saved) => {
      void queries.invalidateQueries({ queryKey: ['libraries'] });
      void queries.invalidateQueries({ queryKey: arrCoverageKey });
      onDone(saved);
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    save.mutate();
  };
  const title = library === undefined ? t('admin.libraries.create') : t('admin.libraries.editTitle', { name: library.name });
  return (
    <form className="card" onSubmit={submit} aria-label={title}>
      <h3>{title}</h3>
      <Field label={t('admin.libraries.name')} value={draft.name} required onChange={(e) => { set({ name: e.target.value }); }} />
      <div className="field">
        <label htmlFor={ids.type}>{t('admin.libraries.type')}</label>
        <select id={ids.type} value={draft.type} disabled={library !== undefined} onChange={(e) => { set({ type: e.target.value, metadataProviders: null }); }}>
          {[...types.values()].map((option) => (
            <option key={option.name} value={option.name}>
              {option.label}
            </option>
          ))}
        </select>
      </div>
      {folders && (
        <div className="field">
          <label htmlFor={ids.folders}>{t('admin.libraries.folders')}</label>
          <textarea id={ids.folders} value={draft.folders} required onChange={(e) => { set({ folders: e.target.value }); }} />
          <p className="hint">{t('admin.libraries.foldersHint')}</p>
        </div>
      )}
      <RatingCountryField value={draft.ratingCountry} onChange={(code) => { set({ ratingCountry: code }); }} />
      {filler ? (
        <div className="field">
          <label htmlFor={ids.age}>{t('admin.libraries.defaultAgeRating')}</label>
          <select
            id={ids.age}
            value={draft.defaultAgeRating}
            aria-describedby={ids.ageHint}
            onChange={(e) => { set({ defaultAgeRating: e.target.value }); }}
          >
            <option value="">{t('admin.libraries.defaultAgeRatingNone')}</option>
            {ageStages.map((age) => (
              <option key={age} value={age}>
                {t('admin.libraries.ageOption', { age })}
              </option>
            ))}
          </select>
          <p className="hint" id={ids.ageHint}>
            {t('admin.libraries.defaultAgeRatingHint')}
          </p>
        </div>
      ) : folders && hasMetadataLanguage(type) && (
        <div className="field">
          <label htmlFor={ids.language}>{t('admin.libraries.language')}</label>
          <select id={ids.language} value={draft.language} onChange={(e) => { set({ language: e.target.value }); }}>
            <option value="">{t('admin.libraries.languageServer')}</option>
            {languageOptions(draft.language).map((tag) => (
              <option key={tag} value={tag}>
                {languageName(tag, i18n.language)}
              </option>
            ))}
          </select>
          <p className="hint">{t('admin.libraries.languageHint')}</p>
        </div>
      )}
      {folders && (
        <>
          <Field
            label={t('admin.libraries.scanSchedule')}
            value={draft.scanSchedule}
            placeholder="0 4 * * *"
            onChange={(e) => { set({ scanSchedule: e.target.value }); }}
          />
          <p className="hint">{t('admin.libraries.scanScheduleHint')}</p>
        </>
      )}
      {providers !== undefined && (
        <ProviderListField value={draft.metadataProviders} type={type} providers={providers} onChange={(next) => { set({ metadataProviders: next }); }} />
      )}
      {hasEpisodeOrdering(type) && (
        <EpisodeOrderingField
          value={draft.episodeOrdering}
          providerIds={draft.metadataProviders}
          type={type}
          providers={providers}
          onChange={(next) => { set({ episodeOrdering: next }); }}
        />
      )}
      {hasEpisodeSettings(type) && (
        <>
          <Field
            label={t('admin.libraries.fileNumbering')}
            value={draft.fileNumbering}
            placeholder="tvdb.aired"
            onChange={(e) => { set({ fileNumbering: e.target.value }); }}
          />
          <p className="hint">{t('admin.libraries.fileNumberingHint')}</p>
        </>
      )}
      {hasAnimeSwitch(type) && (
        <div className="field">
          <label className="choice">
            <input type="checkbox" checked={anime} aria-describedby={ids.animeHint} onChange={(e) => { setAnime(e.target.checked); }} />
            {t('admin.libraries.anime')}
          </label>
          <p className="hint" id={ids.animeHint}>
            {t('admin.libraries.animeHint')}
          </p>
        </div>
      )}
      <ErrorText error={save.error} />
      <div className="actions">
        <IconButton icon="save" label={t('admin.libraries.save')} submit disabled={save.isPending} />
        <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { onDone(null); }} />
      </div>
    </form>
  );
}

function LibraryRow({ library, type, onEdit }: { readonly library: LibraryView; readonly type: LibraryTypeView | undefined; readonly onEdit: () => void }) {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [scanJob, setScanJob] = useState<string | null>(null);
  const [refreshJob, setRefreshJob] = useState<string | null>(null);
  const [trickplayJob, setTrickplayJob] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);
  const path = { params: { path: { id: library.id } } };
  const run = useMutation({
    mutationFn: (action: () => Promise<unknown>) => action(),
    onSettled: () => queries.invalidateQueries({ queryKey: ['libraries'] }),
  });
  const scan = () => {
    run.mutate(async () => {
      setScanJob(unwrap(await api.POST('/api/v1/libraries/{id}/scan', { ...path, body: null })).jobId);
    });
  };
  // Metadaten der ganzen Bibliothek (D79), führt auch Doppel aus der Zeit vor M2 als Versionen zusammen (DEPLOYMENT).
  const refresh = () => {
    run.mutate(async () => {
      setRefreshJob(unwrap(await api.POST('/api/v1/libraries/{id}/refresh', path)).jobId);
    });
  };
  // Vorschaubilder für das Überfahren neu erzeugen (D126), auch für Dateien, die früher scheiterten.
  const trickplay = () => {
    run.mutate(async () => {
      setTrickplayJob(unwrap(await api.POST('/api/v1/libraries/{id}/trickplay', path)).jobId);
    });
  };
  const remove = () => {
    setConfirming(false);
    run.mutate(async () => unwrap(await api.DELETE('/api/v1/libraries/{id}', path)));
  };
  const cancelDelete = () => {
    run.mutate(async () => unwrap(await api.POST('/api/v1/libraries/{id}/cancel-delete', path)));
  };
  const deleting = library.deletingAt !== null;
  // The API refuses changes, scans, refreshes and previews of a library whose type's addon is disabled or missing.
  const unavailable = !library.typeAvailable;
  const folders = unavailable ? library.folders.length > 0 : hasLibraryFolders(type);
  return (
    <tr>
      <th scope="row">{library.name}</th>
      <td>
        {type?.label ?? library.type}
        {unavailable && (
          <>
            {' '}
            <Tag tone="warn" title={t('admin.libraries.typeUnavailableHint')}>
              {t('admin.libraries.typeUnavailable')}
            </Tag>
          </>
        )}
      </td>
      <td>
        <ul className="plain-list">
          {library.folders.map((f) => (
            <li key={f.id}>
              <code>{f.path}</code>
              {f.initialScanCompletedAt === null && <span className="hint"> ({t('admin.libraries.notScanned')})</span>}
            </li>
          ))}
        </ul>
      </td>
      <td>
        {deleting ? (
          <>
            <p>{t('admin.libraries.deletingSince', { date: formatDate(library.deletingAt, i18n.language) })}</p>
            {library.deleteJobId !== null && <JobStatus key={library.deleteJobId} id={library.deleteJobId} label={t('admin.libraries.deleteJob')} />}
          </>
        ) : (
          <p>{t('admin.libraries.active')}</p>
        )}
        {scanJob !== null && <JobStatus key={scanJob} id={scanJob} label={t('admin.libraries.scanJob', { name: library.name })} />}
        {refreshJob !== null && <JobStatus key={refreshJob} id={refreshJob} label={t('admin.libraries.refreshJob', { name: library.name })} />}
        {trickplayJob !== null && <JobStatus key={trickplayJob} id={trickplayJob} label={t('admin.libraries.trickplayJob', { name: library.name })} />}
        <ErrorText error={run.error} />
      </td>
      <td className="actions">
        {deleting ? (
          <IconButton icon="restore" label={t('admin.libraries.cancelDelete')} onClick={cancelDelete} disabled={run.isPending} />
        ) : (
          <>
            <IconButton icon="edit" label={t('admin.libraries.editFor', { name: library.name })} onClick={onEdit} disabled={unavailable} />
            {folders && (
            <>
            <button type="button" onClick={scan} disabled={run.isPending || unavailable} aria-label={t('admin.libraries.scanFor', { name: library.name })}>
              {t('admin.libraries.scan')}
            </button>
            <IconButton icon="refresh" label={t('admin.libraries.refreshFor', { name: library.name })} onClick={refresh} disabled={run.isPending || unavailable} />
            {hasPreviewFrames(type) && (
              <button type="button" onClick={trickplay} disabled={run.isPending} aria-label={t('admin.libraries.trickplayFor', { name: library.name })}>
                {t('admin.libraries.trickplay')}
              </button>
            )}
            </>
            )}
            {confirming ? (
              <span className="confirm">
                <button type="button" className="danger" onClick={remove}>
                  {t('admin.libraries.confirmDelete', { name: library.name })}
                </button>
                <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { setConfirming(false); }} />
              </span>
            ) : (
              <IconButton icon="trash" tone="danger" tipAlign="end" label={t('admin.libraries.deleteFor', { name: library.name })} onClick={() => { setConfirming(true); }} />
            )}
          </>
        )}
      </td>
    </tr>
  );
}

/**
 * Zugriff pro User (D66 Punkt 10): Häkchen je Bibliothek, `PUT /users/{id}/libraries` mit dem frisch gelesenen Stand
 * (Re-Review N-12). Admins sehen alles und haben keine Häkchen.
 */
function AccessMatrix({ libraries }: { readonly libraries: readonly LibraryView[] }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const users = useUsers();
  const visible = libraries.filter((l) => l.deletingAt === null);
  const deleting = new Set(libraries.filter((l) => l.deletingAt !== null).map((l) => l.id));
  const list = users.data ?? [];
  const access = useQueries({
    queries: list
      .filter((u) => u.role !== 'admin')
      .map((u) => ({
        queryKey: ['users', u.id, 'libraries'],
        queryFn: async () => unwrap(await api.GET('/api/v1/users/{id}/libraries', { params: { path: { id: u.id } } })),
      })),
  });
  const byUser = new Map(list.filter((u) => u.role !== 'admin').map((u, i) => [u.id, access[i]?.data?.libraryIds ?? null]));
  const change = useMutation({
    mutationFn: async ({ user, libraryId, granted }: { user: UserView; libraryId: string; granted: boolean }) => {
      const path = { params: { path: { id: user.id } } };
      const fresh = unwrap(await api.GET('/api/v1/users/{id}/libraries', path));
      const libraryIds = toggleAccess(fresh.libraryIds, libraryId, granted, deleting);
      return { user, view: unwrap(await api.PUT('/api/v1/users/{id}/libraries', { ...path, body: { libraryIds } })) };
    },
    onSuccess: ({ user, view }) => {
      queries.setQueryData(['users', user.id, 'libraries'], view);
    },
  });
  if (visible.length === 0) return null;
  return (
    <>
      <h3>{t('admin.libraries.access')}</h3>
      <p className="hint">{t('admin.libraries.accessHint')}</p>
      <ErrorText error={change.error ?? users.error} />
      <table className="matrix">
        <thead>
          <tr>
            <th scope="col">{t('fields.username')}</th>
            {visible.map((l) => (
              <th key={l.id} scope="col">
                {l.name}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {list.map((user) => {
            const granted = byUser.get(user.id);
            return (
              <tr key={user.id}>
                <th scope="row">{user.name}</th>
                {user.role === 'admin' ? (
                  <td className="wide" colSpan={visible.length}>
                    {t('admin.libraries.adminSeesAll')}
                  </td>
                ) : (
                  visible.map((l) => (
                    <td key={l.id}>
                      <input
                        type="checkbox"
                        aria-label={t('admin.libraries.mayView', { user: user.name, library: l.name })}
                        checked={granted?.includes(l.id) ?? false}
                        disabled={granted == null || change.isPending}
                        onChange={(e) => { change.mutate({ user, libraryId: l.id, granted: e.target.checked }); }}
                      />
                    </td>
                  ))
                )}
              </tr>
            );
          })}
        </tbody>
      </table>
    </>
  );
}

export function AdminLibrariesPage() {
  const { t } = useTranslation();
  const queries = useQueryClient();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const providers = useMetadataProviders();
  // The instance list and not the coverage: the coverage asks every Sonarr and Radarr live.
  const arrOff = isAddonOff(useArrInstances().failureReason);
  const [editing, setEditing] = useState<LibraryView | 'new' | null>(null);
  const [saved, setSaved] = useState<string | null>(null);
  // Scan (erster Scan je Ordner) und library-delete ändern die Liste: nach dem Ende neu laden.
  useJobEvents(
    useCallback(
      (job: JobView) => {
        if (job.targetType === 'Library' && isFinished(job.state)) void queries.invalidateQueries({ queryKey: ['libraries'] });
      },
      [queries],
    ),
  );
  const done = (library: LibraryView | null) => {
    setEditing(null);
    setSaved(library?.name ?? null);
  };
  return (
    <section>
      <PageHeader title={t('admin.libraries.title')} />
      {editing === null || types.data === undefined ? (
        <IconButton icon="plus" label={t('admin.libraries.add')} disabled={types.data === undefined} onClick={() => { setSaved(null); setEditing('new'); }} />
      ) : (
        <LibraryForm key={editing === 'new' ? 'new' : editing.id} library={editing === 'new' ? undefined : editing} types={types.data} providers={providers.data} onDone={done} />
      )}
      {saved !== null && <Notice>{t('admin.libraries.saved', { name: saved })}</Notice>}
      <ErrorText error={libraries.error ?? types.error ?? providers.error} />
      {arrOff && (
        <p className="hint" role="note">
          {t('admin.libraries.arrOff')}
        </p>
      )}
      {libraries.data?.length === 0 && <p>{t('admin.libraries.none')}</p>}
      {libraries.data !== undefined && libraries.data.length > 0 && (
        <table>
          <thead>
            <tr>
              <th scope="col">{t('admin.libraries.name')}</th>
              <th scope="col">{t('admin.libraries.type')}</th>
              <th scope="col">{t('admin.libraries.folders')}</th>
              <th scope="col">{t('admin.libraries.status')}</th>
              <th scope="col">{t('admin.libraries.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {libraries.data.map((library) => (
              <LibraryRow key={library.id} library={library} type={types.data?.get(library.type)} onEdit={() => { setSaved(null); setEditing(library); }} />
            ))}
          </tbody>
        </table>
      )}
      {libraries.data !== undefined && <AccessMatrix libraries={libraries.data} />}
    </section>
  );
}
