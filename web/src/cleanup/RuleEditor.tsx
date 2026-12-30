import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useId, useState, type InputHTMLAttributes, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { formatDate, formatGigabytes } from '../ui/format';
import { JobStatus } from '../ui/jobStatus';
import { isBrowsableLibrary, useArrCoverage, useLibraries, useLibraryTypes, type ArrCoverage, type LibraryView } from '../ui/libraries';
import { treeErrorFromPath, usesField, type TreeError } from './conditions';
import { ConditionTree } from './ConditionTree';
import { suggestionsFor, type ConditionVocabulary } from './conditions';
import { Confirm } from './Dialogs';
import { cleanupKeys } from './keys';
import {
  cleanupActions,
  errorCode,
  isReasonCode,
  previewGroups,
  problemLibraries,
  problemPath,
  toNumber,
  
  type CleanupPreview,
  type CleanupPreviewItem,
  type CleanupRuleInput,
  type CleanupRuleView,
  type CleanupScope,
} from './model';
import {
  actionBlocked,
  arrUnknown,
  arrWarning,
  changesMatching,
  draftFromRule,
  draftSnapshot,
  fieldOfCode,
  scopesFor,
  switchUserSet,
  toRuleInput,
  validateDraft,
  type RuleDraft,
  type RuleField,
} from './ruleForm';
import { useDebounced } from '../ui/debounce';
import { PageHeader } from '../ui/blocks';
import { useUsers } from '../ui/users';

/** Verzögerung der Live-Vorschau nach der letzten Änderung. */
export const previewDelayMs = 500;

/** Zustand einer Regel als Text: DryRun mit Grund (`errors.<code>`) oder „scharf seit …“. */
export function useRuleState(): (rule: Pick<CleanupRuleView, 'dryRun' | 'dryRunReason' | 'armedAt'>) => string {
  const { t, i18n } = useTranslation();
  return (rule) => {
    if (!rule.dryRun) return t('admin.cleanup.rules.armedSince', { date: formatDate(rule.armedAt, i18n.language) });
    return rule.dryRunReason == null ? t('admin.cleanup.rules.dryRun') : `${t('admin.cleanup.rules.dryRun')}: ${t(`errors.${rule.dryRunReason}`, { defaultValue: rule.dryRunReason })}`;
  };
}

/** Vokabular des Bedingungsbaums: ändert sich nur mit einer neuen Server-Version. */
export function useConditionVocabulary() {
  const { api } = useServices();
  return useQuery({
    queryKey: cleanupKeys.vocabulary,
    queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules/vocabulary')),
    staleTime: Infinity,
  });
}

/** Seite `/admin/cleanup/rules/$id`. */
export function RuleEditorPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const rule = useQuery({
    queryKey: cleanupKeys.rule(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules/{id}', { params: { path: { id } } })),
  });
  const vocabulary = useConditionVocabulary();
  if (rule.data === undefined || vocabulary.data === undefined)
    return (
      <section aria-labelledby="cleanup-rule-title">
        <PageHeader id="cleanup-rule-title" title={t('admin.cleanup.editor.title')} />
        <ErrorText error={rule.error ?? vocabulary.error} />
        {(rule.isPending || vocabulary.isPending) && <p>…</p>}
      </section>
    );
  return <RuleEditor key={id} rule={rule.data} vocabulary={vocabulary.data} />;
}

/** Editor einer gespeicherten Regel. `base` = zuletzt geladener Stand, gegen den gespeichert und verglichen wird. */
export function RuleEditor({ rule, vocabulary }: { readonly rule: CleanupRuleView; readonly vocabulary: ConditionVocabulary }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const ruleState = useRuleState();
  const libraries = useLibraries();
  const { coverage, off: arrOff } = useArrCoverage();
  const types = useLibraryTypes();
  const users = useUsers();
  const [base, setBase] = useState(rule);
  const [draft, setDraft] = useState<RuleDraft>(() => draftFromRule(rule));
  const [confirmSave, setConfirmSave] = useState(false);
  const [droppedUsers, setDroppedUsers] = useState(0);
  const id = base.id;

  const all = (libraries.data ?? []).filter((l) => isBrowsableLibrary(l, types.data) && (l.deletingAt == null || draft.libraryIds.includes(l.id)));
  const selected = all.filter((l) => draft.libraryIds.includes(l.id));
  const dirty = draftSnapshot(vocabulary, draft) !== draftSnapshot(vocabulary, draftFromRule(base));
  const local = validateDraft(vocabulary, draft);
  const valid = local.fields.length === 0 && local.tree.length === 0;

  const applyView = (view: CleanupRuleView) => {
    setBase(view);
    setDraft(draftFromRule(view));
    client.setQueryData(cleanupKeys.rule(view.id), view);
    void client.invalidateQueries({ queryKey: cleanupKeys.rules });
  };

  const save = useMutation({
    mutationFn: async (input: CleanupRuleInput) => unwrap(await api.PUT('/api/v1/cleanup/rules/{id}', { params: { path: { id } }, body: input })),
    onSuccess: (view) => {
      setConfirmSave(false);
      applyView(view);
    },
    onError: () => {
      setConfirmSave(false);
    },
  });
  const reload = useMutation({
    mutationFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules/{id}', { params: { path: { id } } })),
    onSuccess: (view) => {
      save.reset();
      applyView(view);
    },
  });

  // Live-Vorschau: der ungespeicherte Entwurf als Body, sonst die gespeicherte Regel (leerer Body).
  const draftBody = dirty ? JSON.stringify(toRuleInput(vocabulary, draft, base)) : null;
  const previewKey = useDebounced(`${String(base.version)}|${draftBody ?? ''}`, previewDelayMs);
  const settled = previewKey === `${String(base.version)}|${draftBody ?? ''}`;
  const preview = usePreview(id, previewKey, valid);

  const serverError: unknown = save.error ?? preview.error;
  const serverCode = errorCode(serverError);
  const serverField = fieldOfCode(serverCode);
  const treeErrors: TreeError[] = [...local.tree];
  if (serverField === 'conditions') treeErrors.push(treeErrorFromPath(problemPath(serverError) ?? ''));
  const fieldError = (field: RuleField): ReactNode => {
    const own = local.fields.find((f) => f.field === field);
    if (own !== undefined) return <p className="error">{t(own.key)}</p>;
    return serverField === field && field !== 'conditions' ? <ErrorText error={serverError} /> : null;
  };

  const set = <K extends keyof RuleDraft>(key: K, value: RuleDraft[K]) => {
    setDraft((d) => ({ ...d, [key]: value }));
  };
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (!valid) return;
    if (!base.dryRun && changesMatching(vocabulary, base, draft) && !confirmSave) {
      setConfirmSave(true);
      return;
    }
    save.mutate(toRuleInput(vocabulary, draft, base));
  };
  const conflict = serverCode === 'item.conflict';
  const scopes = scopesFor(selected, types.data);
  const blocked = actionBlocked(draft.action, selected, coverage, draft.conditions);
  const shows = draft.scope === 'show' || draft.scope === 'season' || draft.scope === 'episode';
  const historyMissing = selected.some((l) => l.historyBaselineAt == null);
  const libraryNames = selected.map((l) => l.name).join(', ');
  const suggestions = useSuggestions(vocabulary, draft.libraryIds);

  return (
    <section aria-labelledby="cleanup-rule-title">
      <PageHeader id="cleanup-rule-title" title={t('admin.cleanup.editor.titleOf', { name: base.name })} />
      <p role="status">{ruleState(base)}</p>
      <form className="card cleanup-editor" onSubmit={submit} aria-label={t('admin.cleanup.editor.title')}>
        <TextField label={t('admin.cleanup.editor.name')} value={draft.name} onChange={(v) => { set('name', v); }} error={fieldError('name')} />
        <label className="choice">
          <input type="checkbox" checked={draft.enabled} onChange={(e) => { set('enabled', e.target.checked); }} /> {t('admin.cleanup.editor.enabled')}
        </label>
        <LibraryChoice libraries={all} selected={draft.libraryIds} onChange={(ids) => { set('libraryIds', ids); }} error={fieldError('libraryIds')} />
        <SelectField
          label={t('admin.cleanup.editor.scope')}
          value={draft.scope}
          options={[...new Set([...scopes, draft.scope])].map((s) => ({ value: s, label: t(`admin.cleanup.scopes.${s}`) }))}
          onChange={(v) => { set('scope', v as CleanupScope); }}
          error={fieldError('scope')}
        />
        <ActionField draft={draft} libraries={selected} coverage={coverage} arrOff={arrOff} blocked={blocked} onChange={(v) => { set('action', v); }} error={fieldError('action')} />

        <fieldset>
          <legend>{t('admin.cleanup.tree.title')}</legend>
          <ConditionTree vocabulary={vocabulary} root={draft.conditions} scope={draft.scope} onChange={(root) => { set('conditions', root); }} errors={treeErrors} suggestions={suggestions} historyMissing={historyMissing} />
        </fieldset>

        <fieldset>
          <legend>{t('admin.cleanup.editor.users.title')}</legend>
          <UserSetField
            draft={draft}
            users={users.data ?? []}
            dropped={droppedUsers}
            onChange={(next, dropped) => {
              setDraft(next);
              setDroppedUsers(dropped);
            }}
          />
          {fieldError('users')}
          <label className="choice">
            <input type="checkbox" checked={draft.excludeGuests} onChange={(e) => { set('excludeGuests', e.target.checked); }} /> {t('admin.cleanup.editor.excludeGuests')}
          </label>
        </fieldset>

        <fieldset>
          <legend>{t('admin.cleanup.editor.timing')}</legend>
          <TextField label={t('admin.cleanup.editor.graceDays')} type="number" min={0} max={3650} value={draft.graceDays} onChange={(v) => { set('graceDays', v); }} error={fieldError('graceDays')} />
          <TextField
            label={t('admin.cleanup.editor.schedule')}
            value={draft.schedule}
            placeholder="0 4 * * *"
            hint={t('admin.cleanup.editor.scheduleHint')}
            onChange={(v) => { set('schedule', v); }}
            error={fieldError('schedule')}
          />
          <TextField label={t('admin.cleanup.editor.maxItems')} type="number" min={1} value={draft.maxItemsPerRun} hint={t('admin.cleanup.editor.limitHint')} onChange={(v) => { set('maxItemsPerRun', v); }} />
          <TextField label={t('admin.cleanup.editor.maxGb')} type="number" min={0} step="any" value={draft.maxGbPerRun} hint={t('admin.cleanup.editor.limitHint')} onChange={(v) => { set('maxGbPerRun', v); }} error={fieldError('limits')} />
          <TextField label={t('admin.cleanup.editor.activePlaybackDays')} type="number" min={0} max={3650} value={draft.activePlaybackDays} onChange={(v) => { set('activePlaybackDays', v); }} error={fieldError('activePlaybackDays')} />
          {shows && (
            <label className="choice">
              <input type="checkbox" checked={draft.excludeContinuing} onChange={(e) => { set('excludeContinuing', e.target.checked); }} /> {t('admin.cleanup.editor.excludeContinuing')}
            </label>
          )}
        </fieldset>

        {conflict && (
          <div className="notice" role="status">
            {t('admin.cleanup.editor.conflict')}{' '}
            <IconButton icon="refresh" label={t('admin.cleanup.editor.reload')} disabled={reload.isPending} onClick={() => { reload.mutate(); }} />
          </div>
        )}
        {serverField === null && !conflict && save.error !== null && <ErrorText error={save.error} />}
        {confirmSave ? (
          <Confirm confirmLabel={t('admin.cleanup.editor.saveAnyway')} busy={save.isPending} onConfirm={() => { save.mutate(toRuleInput(vocabulary, draft, base)); }} onCancel={() => { setConfirmSave(false); }}>
            {t('admin.cleanup.editor.backToDryRun')}
          </Confirm>
        ) : (
          <div className="actions">
            <IconButton icon="save" label={t('admin.cleanup.editor.save')} submit disabled={!dirty || save.isPending || conflict} />
            {dirty && (
              <IconButton icon="restore" label={t('admin.cleanup.editor.discard')} onClick={() => { setDraft(draftFromRule(base)); save.reset(); }} />
            )}
          </div>
        )}
        {save.isSuccess && !dirty && <p role="status">{t('admin.cleanup.editor.saved')}</p>}
      </form>

      <PreviewView preview={preview.data} running={preview.isFetching || !settled} valid={valid} />

      <RuleControls rule={base} dirty={dirty} libraryNames={libraryNames} libraries={all} onRule={applyView} />
    </section>
  );
}

function usePreview(id: string, key: string, enabled: boolean) {
  const { api } = useServices();
  return useQuery({
    queryKey: cleanupKeys.preview(id, key),
    queryFn: async ({ signal }) => {
      const body = key.slice(key.indexOf('|') + 1);
      return unwrap(
        await api.POST('/api/v1/cleanup/rules/{id}/preview', {
          params: { path: { id } },
          body: body === '' ? null : (JSON.parse(body) as CleanupRuleInput),
          signal,
        }),
      );
    },
    enabled,
    retry: false,
    placeholderData: keepPreviousData,
  });
}

/**
 * Vorschläge für Listen-Felder (Genres, Tags, Collections) der gewählten Bibliotheken: ein `GET /items/facets` je Bibliothek, vereinigt.
 * `scope=rules` lists only the collections rules act on (TMDB/NFO and shared, D155 (s)).
 */
function useSuggestions(vocabulary: ConditionVocabulary, libraryIds: readonly string[]): ReadonlyMap<string, readonly string[]> {
  const { api } = useServices();
  const ids = [...libraryIds].sort();
  const facets = useQuery({
    queryKey: ['items', 'facets', 'cleanup-suggestions', ids],
    queryFn: async () => Promise.all(ids.map(async (libraryId) => unwrap(await api.GET('/api/v1/items/facets', { params: { query: { libraryId, scope: 'rules' } } })))),
    enabled: ids.length > 0,
    staleTime: 60_000,
  });
  return suggestionsFor(vocabulary, facets.data ?? []);
}

function TextField({
  label,
  value,
  onChange,
  error,
  hint,
  ...input
}: {
  readonly label: string;
  readonly value: string;
  readonly onChange: (value: string) => void;
  readonly error?: ReactNode;
  readonly hint?: string;
} & Omit<InputHTMLAttributes<HTMLInputElement>, 'value' | 'onChange'>) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input id={id} value={value} aria-invalid={error != null && error !== false ? true : undefined} onChange={(e) => { onChange(e.target.value); }} {...input} />
      {hint !== undefined && <p className="hint">{hint}</p>}
      {error}
    </div>
  );
}

function SelectField({
  label,
  value,
  options,
  onChange,
  error,
}: {
  readonly label: string;
  readonly value: string;
  readonly options: readonly { value: string; label: string; disabled?: boolean }[];
  readonly onChange: (value: string) => void;
  readonly error?: ReactNode;
}) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} onChange={(e) => { onChange(e.target.value); }}>
        {options.map((o) => (
          <option key={o.value} value={o.value} disabled={o.disabled}>
            {o.label}
          </option>
        ))}
      </select>
      {error}
    </div>
  );
}

export function LibraryChoice({
  libraries,
  selected,
  onChange,
  error,
}: {
  readonly libraries: readonly LibraryView[];
  readonly selected: readonly string[];
  readonly onChange: (ids: string[]) => void;
  readonly error?: ReactNode;
}) {
  const { t } = useTranslation();
  return (
    <fieldset>
      <legend>{t('admin.cleanup.editor.libraries')}</legend>
      {libraries.map((l) => (
        <label key={l.id} className="choice">
          <input
            type="checkbox"
            checked={selected.includes(l.id)}
            onChange={(e) => {
              onChange(e.target.checked ? [...selected, l.id] : selected.filter((x) => x !== l.id));
            }}
          />{' '}
          {l.name}
        </label>
      ))}
      {error}
    </fieldset>
  );
}

export function ActionField({
  draft,
  libraries,
  coverage,
  arrOff,
  blocked,
  onChange,
  error,
  suggested,
}: {
  readonly draft: Pick<RuleDraft, 'action' | 'conditions'>;
  readonly libraries: readonly LibraryView[];
  readonly coverage: ArrCoverage | undefined;
  readonly arrOff: boolean;
  readonly blocked: string | null;
  readonly onChange: (action: RuleDraft['action']) => void;
  readonly error?: ReactNode;
  /** Aktion einer Vorlage, wenn sie von der Vorbelegung abweicht (Hinweis, M-4). */
  readonly suggested?: RuleDraft['action'] | null;
}) {
  const { t } = useTranslation();
  const disk = usesField(draft.conditions, 'diskFreePercent');
  return (
    <div>
      <SelectField
        label={t('admin.cleanup.editor.action')}
        value={draft.action}
        options={cleanupActions.map((a) => ({ value: a, label: t(`admin.cleanup.actions.${a}`), disabled: a === 'moveToTrash' && disk && draft.action !== a }))}
        onChange={(v) => { onChange(v as RuleDraft['action']); }}
        error={error}
      />
      {blocked !== null && <p className="hint">{t(blocked)}</p>}
      {arrWarning(draft.action, libraries, coverage) && (
        <p className="hint" role="note">
          {t('admin.cleanup.editor.actionNotes.arrReload')}
        </p>
      )}
      {arrUnknown(draft.action, libraries, coverage) && (
        <p className="hint" role="note">
          {t('admin.cleanup.editor.actionNotes.arrUnknown')}
        </p>
      )}
      {arrOff && (
        <p className="hint" role="note">
          {t('admin.cleanup.editor.actionNotes.arrOff')}
        </p>
      )}
      {suggested != null && suggested !== draft.action && <p className="hint">{t('admin.cleanup.editor.actionNotes.template', { action: t(`admin.cleanup.actions.${suggested}`) })}</p>}
    </div>
  );
}

/** Zählmenge (D27): automatisch mit optionalen `include`/`exclude` je User, feste Auswahl nur `include`. */
function UserSetField({
  draft,
  users,
  dropped,
  onChange,
}: {
  readonly draft: RuleDraft;
  readonly users: readonly { id: string; name: string; disabled: boolean; isGuest: boolean }[];
  readonly dropped: number;
  readonly onChange: (draft: RuleDraft, dropped: number) => void;
}) {
  const { t } = useTranslation();
  const modeOf = (userId: string) => draft.users.find((u) => u.userId === userId)?.mode ?? '';
  const setMode = (userId: string, mode: string) => {
    const rest = draft.users.filter((u) => u.userId !== userId);
    onChange({ ...draft, users: mode === 'include' || mode === 'exclude' ? [...rest, { userId, mode }] : rest }, 0);
  };
  return (
    <>
      <SelectField
        label={t('admin.cleanup.editor.users.set')}
        value={draft.userSet}
        options={[
          { value: 'automatic', label: t('admin.cleanup.editor.users.automatic') },
          { value: 'explicit', label: t('admin.cleanup.editor.users.explicit') },
        ]}
        onChange={(v) => {
          const result = switchUserSet(draft, v === 'explicit' ? 'explicit' : 'automatic');
          onChange(result.draft, result.dropped);
        }}
      />
      {dropped > 0 && <p role="status">{t('admin.cleanup.editor.users.dropped', { count: dropped })}</p>}
      <table>
        <caption>{t('admin.cleanup.editor.users.title')}</caption>
        <thead>
          <tr>
            <th scope="col">{t('admin.cleanup.editor.users.user')}</th>
            <th scope="col">{t('admin.cleanup.editor.users.mode')}</th>
          </tr>
        </thead>
        <tbody>
          {users.map((u) => (
            <tr key={u.id}>
              <th scope="row">
                {u.name}
                {u.disabled && ` (${t('admin.cleanup.editor.users.disabled')})`}
                {u.isGuest && ` (${t('admin.cleanup.editor.users.guest')})`}
              </th>
              <td>
                <select
                  aria-label={t('admin.cleanup.editor.users.modeOf', { name: u.name })}
                  value={modeOf(u.id)}
                  onChange={(e) => {
                    setMode(u.id, e.target.value);
                  }}
                >
                  <option value="">{draft.userSet === 'explicit' ? t('admin.cleanup.editor.users.notSelected') : t('admin.cleanup.editor.users.byActivity')}</option>
                  <option value="include">{t('admin.cleanup.editor.users.include')}</option>
                  {draft.userSet === 'automatic' && <option value="exclude">{t('admin.cleanup.editor.users.exclude')}</option>}
                </select>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </>
  );
}

/** Vorschau: Anzahl und Summe nur der Treffer (`count`, `bytes`), Liste in drei Gruppen in der Reihenfolge des Servers. */
export function PreviewView({ preview, running, valid }: { readonly preview: CleanupPreview | undefined; readonly running: boolean; readonly valid: boolean }) {
  const { t, i18n } = useTranslation();
  const groups = preview === undefined ? null : previewGroups(preview.items);
  return (
    <section className="card" aria-labelledby="cleanup-preview">
      <h3 id="cleanup-preview">{t('admin.cleanup.preview.title')}</h3>
      {!valid && <p className="hint">{t('admin.cleanup.preview.invalid')}</p>}
      {valid && running && <p role="status">{t('admin.cleanup.preview.running')}</p>}
      {preview !== undefined && groups !== null && (
        <>
          <p role="status">
            {t('admin.cleanup.preview.summary', { count: toNumber(preview.count), size: formatGigabytes(preview.bytes, i18n.language) })}
          </p>
          <PreviewGroup title={t('admin.cleanup.preview.matched')} items={groups.matched} />
          <PreviewGroup title={t('admin.cleanup.preview.kept')} items={groups.kept} />
          <PreviewGroup title={t('admin.cleanup.preview.unknown')} items={groups.unknown} />
          {preview.truncated && <p className="hint">{t('admin.cleanup.preview.truncated')}</p>}
        </>
      )}
    </section>
  );
}

function PreviewGroup({ title, items }: { readonly title: string; readonly items: readonly CleanupPreviewItem[] }) {
  const { t, i18n } = useTranslation();
  const id = useId();
  if (items.length === 0) return null;
  const reason = (r: string) => (isReasonCode(r) ? t(`errors.${r}`, { defaultValue: r }) : t(`admin.cleanup.fields.${r}`, { defaultValue: r }));
  return (
    <section aria-labelledby={id}>
      <h4 id={id}>{title}</h4>
      <ul className="plain-list">
        {items.map((item) => (
          <li key={`${item.itemId}:${item.mediaVersionId ?? ''}`}>
            <Link to="/item/$id" params={{ id: item.itemId }}>
              {item.title}
            </Link>{' '}
            · {formatGigabytes(item.bytes, i18n.language)}
            {item.reasons.length > 0 && ` · ${item.reasons.map(reason).join(', ')}`}
            {item.waitingFor.length > 0 && ` · ${t('admin.cleanup.preview.waitingFor', { users: item.waitingFor.join(', ') })}`}
            {item.keptBy != null && item.keptBy.length > 0 && ` · ${t('admin.cleanup.preview.keptBy', { users: item.keptBy.join(', ') })}`}
          </li>
        ))}
      </ul>
    </section>
  );
}

/** Scharf schalten, zurück in den DryRun, jetzt ausführen und löschen: wirken auf die gespeicherte Regel (M-3). */
function RuleControls({
  rule,
  dirty,
  libraryNames,
  libraries,
  onRule,
}: {
  readonly rule: CleanupRuleView;
  readonly dirty: boolean;
  readonly libraryNames: string;
  readonly libraries: readonly LibraryView[];
  readonly onRule: (view: CleanupRuleView) => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const navigate = useNavigate();
  const [confirm, setConfirm] = useState<'arm' | 'delete' | null>(null);
  const [jobId, setJobId] = useState<string | null>(null);
  const stored = usePreview(rule.id, `${String(rule.version)}|`, confirm === 'arm');
  const arm = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/cleanup/rules/{id}/arm', { params: { path: { id: rule.id } } })),
    onSuccess: (view) => {
      setConfirm(null);
      onRule(view);
    },
    onError: () => {
      setConfirm(null);
    },
  });
  const disarm = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/cleanup/rules/{id}/disarm', { params: { path: { id: rule.id } } })),
    onSuccess: onRule,
  });
  const run = useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/cleanup/rules/{id}/run', { params: { path: { id: rule.id } } })),
    onSuccess: (job) => {
      setJobId(job.jobId);
      void client.invalidateQueries({ queryKey: cleanupKeys.runsPrefix });
    },
  });
  const remove = useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/cleanup/rules/{id}', { params: { path: { id: rule.id } } }));
    },
    onSuccess: async () => {
      client.removeQueries({ queryKey: cleanupKeys.rule(rule.id) });
      void client.invalidateQueries({ queryKey: cleanupKeys.rules });
      void client.invalidateQueries({ queryKey: cleanupKeys.candidatesPrefix });
      await navigate({ to: '/admin/cleanup/rules' });
    },
    onError: () => {
      setConfirm(null);
    },
  });
  const baselineMissing = errorCode(arm.error) === 'cleanup.rule.history_baseline_missing' ? problemLibraries(arm.error) : [];
  const storedCount = stored.data === undefined ? '…' : String(toNumber(stored.data.count));
  return (
    <section className="card" aria-labelledby="cleanup-controls">
      <h3 id="cleanup-controls">{t('admin.cleanup.controls.title')}</h3>
      {dirty && <p className="hint">{t('admin.cleanup.controls.saveFirst')}</p>}
      {confirm === 'arm' ? (
        <Confirm confirmLabel={t('admin.cleanup.controls.armConfirm')} busy={arm.isPending} onConfirm={() => { arm.mutate(); }} onCancel={() => { setConfirm(null); }}>
          {t('admin.cleanup.controls.armQuestion', { action: t(`admin.cleanup.actions.${rule.action ?? 'notifyOnly'}`), libraries: libraryNames, count: storedCount })}
        </Confirm>
      ) : confirm === 'delete' ? (
        <Confirm confirmLabel={t('admin.cleanup.controls.deleteConfirm')} busy={remove.isPending} onConfirm={() => { remove.mutate(); }} onCancel={() => { setConfirm(null); }}>
          {t('admin.cleanup.controls.deleteQuestion', { name: rule.name })}
        </Confirm>
      ) : (
        <div className="actions">
          {rule.dryRun ? (
            <button type="button" disabled={dirty || arm.isPending} onClick={() => { arm.reset(); setConfirm('arm'); }}>
              {t('admin.cleanup.controls.arm')}
            </button>
          ) : (
            <button type="button" disabled={dirty || disarm.isPending} onClick={() => { disarm.mutate(); }}>
              {t('admin.cleanup.controls.disarm')}
            </button>
          )}
          <button type="button" disabled={dirty || run.isPending} onClick={() => { run.mutate(); }}>
            {t('admin.cleanup.controls.run')}
          </button>
          <IconButton icon="trash" tone="danger" label={t('admin.cleanup.controls.delete')} onClick={() => { setConfirm('delete'); }} />
        </div>
      )}
      {!rule.dryRun && <p className="hint">{t('admin.cleanup.controls.disarmHint')}</p>}
      {baselineMissing.length > 0 ? (
        <BaselinePanel libraryIds={baselineMissing} libraries={libraries} />
      ) : (
        <ErrorText error={arm.error} />
      )}
      <ErrorText error={disarm.error ?? remove.error} />
      {errorCode(run.error) === 'cleanup.run_paused' ? <PausedRunLink ruleId={rule.id} /> : <ErrorText error={run.error} />}
      {jobId !== null && <JobStatus key={jobId} id={jobId} label={t('admin.cleanup.controls.runJob')} />}
    </section>
  );
}

/** 409 `cleanup.run_paused` trägt keine Lauf-ID: den angehaltenen Lauf der Regel aus der Liste nehmen (N-7). */
function PausedRunLink({ ruleId }: { readonly ruleId: string }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const runs = useQuery({
    queryKey: cleanupKeys.runs(ruleId),
    queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/runs', { params: { query: { ruleId } } })),
  });
  const paused = runs.data?.find((r) => r.state === 'paused');
  return (
    <p className="error" role="alert">
      {t('errors.cleanup.run_paused')}{' '}
      {paused !== undefined && (
        <Link to="/admin/cleanup/runs/$id" params={{ id: paused.id }}>
          {t('admin.cleanup.controls.openPaused')}
        </Link>
      )}
    </p>
  );
}

/**
 * 409 `cleanup.rule.history_baseline_missing` (D19, H-2): je genannter Bibliothek „Keine Vor-Historie bestätigen“ →
 * `POST /libraries/{id}/history-baseline` ohne Body, danach die Bibliotheken neu laden und `arm` erneut anbieten.
 */
export function BaselinePanel({ libraryIds, libraries }: { readonly libraryIds: readonly string[]; readonly libraries: readonly LibraryView[] }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const [asking, setAsking] = useState<string | null>(null);
  const [done, setDone] = useState<ReadonlySet<string>>(new Set());
  const confirm = useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.POST('/api/v1/libraries/{id}/history-baseline', { params: { path: { id } } }));
      return id;
    },
    onSuccess: (id) => {
      setAsking(null);
      setDone((d) => new Set([...d, id]));
      void client.invalidateQueries({ queryKey: ['libraries'] });
    },
  });
  const name = (id: string) => libraries.find((l) => l.id === id)?.name ?? id;
  return (
    <div className="notice" role="status">
      <p>{t('errors.cleanup.rule.history_baseline_missing')}</p>
      <ul className="plain-list">
        {libraryIds.map((id) => (
          <li key={id}>
            {name(id)}{' '}
            {done.has(id) ? (
              t('admin.cleanup.baseline.done')
            ) : asking === id ? (
              <Confirm confirmLabel={t('admin.cleanup.baseline.confirm')} busy={confirm.isPending} onConfirm={() => { confirm.mutate(id); }} onCancel={() => { setAsking(null); }}>
                {t('admin.cleanup.baseline.question', { library: name(id) })}
              </Confirm>
            ) : (
              <button type="button" onClick={() => { setAsking(id); }}>
                {t('admin.cleanup.baseline.button', { library: name(id) })}
              </button>
            )}
          </li>
        ))}
      </ul>
      {done.size === libraryIds.length && <p>{t('admin.cleanup.baseline.armAgain')}</p>}
      <ErrorText error={confirm.error} />
    </div>
  );
}

