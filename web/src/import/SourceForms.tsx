import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { ErrorText, Field, useErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { isBrowsableLibrary, useLibraries, useLibraryTypes } from '../ui/libraries';
import {
  draftFromSource,
  importKeys,
  toSourceUpdate,
  type ImportSourceView,
  type MappingDraft,
  type SourceDraft,
  type SourceLibraryView,
  type SourceType,
} from './model';

/** Fehlercode einer API-Antwort oder `null`. */
export function errorCode(error: unknown): string | null {
  return error instanceof ApiError ? error.problem.code : null;
}

/**
 * Schritt 1 (Re-Review R-M8): Typ, Name, URL, Token → `POST /import/sources` (der Server testet dabei, D46). Danach
 * öffnet die Seite die Einstellungen der neuen Quelle (Schritt 2: Test, Bibliotheken, Pfad-Mapping, Zeitplan).
 */
export function SourceCreateForm({
  types,
  onDone,
}: {
  readonly types: readonly SourceType[];
  readonly onDone: (created: ImportSourceView | null) => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const typeId = useId();
  const [type, setType] = useState<string>(types[0] ?? '');
  const [name, setName] = useState('');
  const [url, setUrl] = useState('');
  const [token, setToken] = useState('');
  const create = useMutation({
    mutationFn: async () =>
      unwrap(await api.POST('/api/v1/import/sources', { body: { type, name: name.trim(), url: url.trim(), token: token.trim() === '' ? null : token.trim(), parallelMode: false } })),
    onSuccess: (created) => {
      void queries.invalidateQueries({ queryKey: importKeys.sources });
      onDone(created);
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    create.mutate();
  };
  return (
    <form className="card" onSubmit={submit} aria-label={t('admin.import.create')}>
      <h3>{t('admin.import.create')}</h3>
      <p className="hint">{t('admin.import.createHint')}</p>
      <div className="field">
        <label htmlFor={typeId}>{t('admin.import.type')}</label>
        <select id={typeId} value={type} onChange={(e) => { setType(e.target.value); }}>
          {types.map((s) => (
            <option key={s} value={s}>
              {t(`admin.import.types.${s}`)}
            </option>
          ))}
        </select>
      </div>
      <Field label={t('admin.import.name')} value={name} required onChange={(e) => { setName(e.target.value); }} />
      <Field label={t('admin.import.url')} value={url} required type="url" placeholder="http://plex:32400" onChange={(e) => { setUrl(e.target.value); }} />
      <Field label={t('admin.import.token')} value={token} type="password" autoComplete="off" onChange={(e) => { setToken(e.target.value); }} />
      <p className="hint">{t('admin.import.tokenHint')}</p>
      <ErrorText error={create.error} />
      <div className="actions">
        <button type="submit" disabled={create.isPending}>
          {t('admin.import.createSubmit')}
        </button>
        <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { onDone(null); }} />
      </div>
    </form>
  );
}

/** Pfad-Mapping als Zeilen (Quelle sieht → Snugshelf sieht). */
function MappingRows({ rows, onChange }: { readonly rows: readonly MappingDraft[]; readonly onChange: (rows: MappingDraft[]) => void }) {
  const { t } = useTranslation();
  const set = (index: number, patch: Partial<MappingDraft>) => {
    onChange(rows.map((r, i) => (i === index ? { ...r, ...patch } : r)));
  };
  return (
    <fieldset>
      <legend>{t('admin.import.pathMappings')}</legend>
      <p className="hint">{t('admin.import.pathMappingsHint')}</p>
      {rows.map((row, index) => (
        // Zeilen haben keine eigene Id, die Position ist der Schlüssel.
        <div className="import-mapping" key={index}>
          <Field label={t('admin.import.mappingFrom', { n: index + 1 })} value={row.from} placeholder="/data/movies" onChange={(e) => { set(index, { from: e.target.value }); }} />
          <Field label={t('admin.import.mappingTo', { n: index + 1 })} value={row.to} placeholder="/media/movies" onChange={(e) => { set(index, { to: e.target.value }); }} />
          <IconButton icon="cross" tipAlign="end" label={t('admin.import.mappingRemove', { n: index + 1 })} onClick={() => { onChange(rows.filter((_, i) => i !== index)); }} />
        </div>
      ))}
      <IconButton icon="plus" label={t('admin.import.mappingAdd')} onClick={() => { onChange([...rows, { from: '', to: '' }]); }} />
    </fieldset>
  );
}

/**
 * Zuordnung Quell-Bibliothek → Snugshelf-Bibliothek. Aktive Quellen nehmen die Liste aus dem Test, archivierte nur die
 * gespeicherten Zuordnungen (ohne Namen, der Test ist dort gesperrt).
 */
function LibraryMapping({
  sourceLibraries,
  choice,
  onChange,
}: {
  readonly sourceLibraries: readonly Pick<SourceLibraryView, 'key' | 'name'>[];
  readonly choice: Readonly<Record<string, string>>;
  readonly onChange: (choice: Record<string, string>) => void;
}) {
  const { t } = useTranslation();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const active = libraries.data?.filter((l) => l.deletingAt === null && isBrowsableLibrary(l, types.data)) ?? [];
  return (
    <fieldset>
      <legend>{t('admin.import.libraries')}</legend>
      <p className="hint">{t('admin.import.librariesHint')}</p>
      <ErrorText error={libraries.error} />
      {sourceLibraries.length === 0 && <p>{t('admin.import.noSourceLibraries')}</p>}
      {sourceLibraries.map((library) => (
        <LibrarySelect
          key={library.key}
          label={library.name}
          value={choice[library.key] ?? ''}
          options={active}
          onChange={(value) => { onChange({ ...choice, [library.key]: value }); }}
        />
      ))}
    </fieldset>
  );
}

function LibrarySelect({
  label,
  value,
  options,
  onChange,
}: {
  readonly label: string;
  readonly value: string;
  readonly options: readonly { id: string; name: string }[];
  readonly onChange: (value: string) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} onChange={(e) => { onChange(e.target.value); }}>
        <option value="">{t('admin.import.libraryNone')}</option>
        {options.map((l) => (
          <option key={l.id} value={l.id}>
            {l.name}
          </option>
        ))}
        {value !== '' && !options.some((l) => l.id === value) && <option value={value}>{t('admin.import.libraryUnknown')}</option>}
      </select>
    </div>
  );
}

/** Test der Quelle (`POST …/test`): Instanz und Bibliotheken. Läuft beim Öffnen und auf Knopfdruck. */
function useSourceTest(source: ImportSourceView) {
  const { api } = useServices();
  return useQuery({
    queryKey: importKeys.test(source.id),
    enabled: source.archivedAt === null && source.typeAvailable,
    retry: false,
    staleTime: Infinity,
    queryFn: async () => unwrap(await api.POST('/api/v1/import/sources/{id}/test', { params: { path: { id: source.id } } })),
  });
}

/**
 * Schritt 2 und Bearbeiten (`PUT /import/sources/{id}`, nur Änderungen). Archivierte Quellen zeigen nur Pfad-Mapping
 * und Zuordnung (D44). Bei `import.source_instance_mismatch` fragt das Formular, ob der Server umgezogen ist, und
 * schickt dann `acceptNewInstance` (D46). `import.schedule_invalid` steht am Feld Zeitplan.
 */
export function SourceSettings({ source, onSaved }: { readonly source: ImportSourceView; readonly onSaved: (saved: ImportSourceView) => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const errorText = useErrorText();
  const ids = { parallel: useId(), schedule: useId(), scheduleError: useId(), age: useId() };
  const [draft, setDraft] = useState<SourceDraft>(() => draftFromSource(source));
  const [mismatch, setMismatch] = useState(false);
  const archived = source.archivedAt !== null;
  const test = useSourceTest(source);
  const set = (patch: Partial<SourceDraft>) => {
    setDraft((d) => ({ ...d, ...patch }));
  };
  const save = useMutation({
    mutationFn: async (acceptNewInstance: boolean) =>
      unwrap(await api.PUT('/api/v1/import/sources/{id}', { params: { path: { id: source.id } }, body: toSourceUpdate(draft, source, acceptNewInstance) })),
    onMutate: () => {
      setMismatch(false);
    },
    onSuccess: (saved) => {
      queries.setQueryData<ImportSourceView[]>(importKeys.sources, (old) => old?.map((s) => (s.id === saved.id ? saved : s)));
      void queries.invalidateQueries({ queryKey: importKeys.test(saved.id) });
      setDraft(draftFromSource(saved));
      onSaved(saved);
    },
    onError: (error) => {
      if (errorCode(error) === 'import.source_instance_mismatch') setMismatch(true);
    },
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    save.mutate(false);
  };
  const code = errorCode(save.error);
  const scheduleInvalid = code === 'import.schedule_invalid';
  // Bibliotheken aus dem Test, dazu gespeicherte, die die Quelle nicht mehr meldet.
  const tested = test.data?.libraries ?? [];
  const sourceLibraries = [
    ...tested.map((l) => ({ key: l.key, name: `${l.name} (${t(`admin.import.kinds.${l.kind}`, { defaultValue: l.kind })})` })),
    ...source.libraries
      .filter((m) => !tested.some((l) => l.key === m.sourceLibraryKey))
      .map((m) => ({ key: m.sourceLibraryKey, name: t('admin.import.sourceLibraryKey', { key: m.sourceLibraryKey }) })),
  ];
  const title = t('admin.import.settingsTitle', { name: source.name });
  return (
    <form className="card wide-card" onSubmit={submit} aria-label={title}>
      <h3>{title}</h3>
      {archived && <p className="hint">{t('admin.import.archivedReadonly')}</p>}
      {!source.typeAvailable && <p className="import-warning">{t('errors.import.source_type_unavailable')}</p>}
      {!archived && (
        <>
          {source.typeAvailable && (
            <>
              <div className="import-test" role="status">
                {test.isFetching && <span>{t('admin.import.testing')}</span>}
                {test.data !== undefined && !test.isFetching && (
                  <span>
                    {t('admin.import.testOk', { version: test.data.version ?? '–', platform: t(`admin.import.platforms.${test.data.platform}`) })}
                  </span>
                )}
                {test.data?.instanceMatches === false && <span className="error">{t('admin.import.instanceChanged')}</span>}
              </div>
              <ErrorText error={test.error} />
            </>
          )}
          <IconButton icon="refresh" label={t('admin.import.test')} onClick={() => void test.refetch()} disabled={test.isFetching || !source.typeAvailable} />
          <Field label={t('admin.import.name')} value={draft.name} required onChange={(e) => { set({ name: e.target.value }); }} />
          <Field label={t('admin.import.url')} value={draft.url} required type="url" onChange={(e) => { set({ url: e.target.value }); }} />
          <Field label={t('admin.import.token')} value={draft.token} type="password" autoComplete="off" onChange={(e) => { set({ token: e.target.value }); }} />
          <p className="hint">{source.hasToken ? t('admin.import.tokenKept') : t('admin.import.tokenHint')}</p>
        </>
      )}
      <LibraryMapping sourceLibraries={sourceLibraries} choice={draft.libraries} onChange={(libraries) => { set({ libraries }); }} />
      <MappingRows rows={draft.mappings} onChange={(mappings) => { set({ mappings }); }} />
      {!archived && (
        <>
          <div className="field">
            <label htmlFor={ids.schedule}>{t('admin.import.schedule')}</label>
            <input
              id={ids.schedule}
              value={draft.schedule}
              placeholder="0 3 * * *"
              aria-invalid={scheduleInvalid}
              aria-describedby={scheduleInvalid ? ids.scheduleError : undefined}
              onChange={(e) => { set({ schedule: e.target.value }); }}
            />
            {scheduleInvalid && (
              <p id={ids.scheduleError} className="error">
                {errorText(save.error)}
              </p>
            )}
          </div>
          <p className="hint">{t('admin.import.scheduleHint')}</p>
          <div className="choice">
            <input id={ids.parallel} type="checkbox" checked={draft.parallelMode} onChange={(e) => { set({ parallelMode: e.target.checked }); }} />
            <label htmlFor={ids.parallel}>{t('admin.import.parallelMode')}</label>
          </div>
          <p className="hint">{t('admin.import.parallelModeHint')}</p>
          {draft.parallelMode && (
            <div className="field">
              <label htmlFor={ids.age}>{t('admin.import.maxImportAgeHours')}</label>
              <input id={ids.age} type="number" min={1} value={draft.maxImportAgeHours} onChange={(e) => { set({ maxImportAgeHours: e.target.value }); }} />
            </div>
          )}
        </>
      )}
      {!scheduleInvalid && !mismatch && <ErrorText error={save.error} />}
      {mismatch && (
        <div className="confirm" role="alert">
          <p>{t('errors.import.source_instance_mismatch')}</p>
          <button type="button" className="danger" onClick={() => { save.mutate(true); }}>
            {t('admin.import.acceptNewInstance')}
          </button>
          <IconButton icon="cross" label={t('actions.cancel')} onClick={() => { setMismatch(false); }} />
        </div>
      )}
      <div className="actions">
        <IconButton icon="save" label={t('admin.import.save')} submit disabled={save.isPending} />
      </div>
    </form>
  );
}
