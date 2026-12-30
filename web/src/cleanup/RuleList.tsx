import { unwrap } from '../api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate } from '@tanstack/react-router';
import { useId, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { formatDate } from '../ui/format';
import { isBrowsableLibrary, useArrCoverage, useLibraries, useLibraryTypes, type LibraryView } from '../ui/libraries';
import { draftTree, usesField } from './conditions';
import { Modal } from './Dialogs';
import { cleanupKeys } from './keys';
import { errorCode, type CleanupAction, type CleanupRuleTemplate, type CleanupScope } from './model';
import { ActionField, LibraryChoice, useRuleState } from './RuleEditor';
import { actionBlocked, defaultAction, fieldOfCode, fitScope, scopesFor } from './ruleForm';
import { PageHeader } from '../ui/blocks';
import { IconButton } from '../ui/IconButton';

export function useRules() {
  const { api } = useServices();
  return useQuery({ queryKey: cleanupKeys.rules, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules')) });
}

/** `/admin/cleanup/rules`: Liste mit Zustand und letztem Lauf, Anlegen leer oder aus einer Vorlage. */
export function RulesPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const rules = useRules();
  const libraries = useLibraries();
  const libraryTypes = useLibraryTypes();
  const templates = useQuery({ queryKey: cleanupKeys.templates, queryFn: async () => unwrap(await api.GET('/api/v1/cleanup/rules/templates')) });
  const ruleState = useRuleState();
  const [creating, setCreating] = useState<CleanupRuleTemplate | 'empty' | null>(null);
  const opener = useRef<HTMLElement | null>(null);
  const libraryName = (id: string) => libraries.data?.find((l) => l.id === id)?.name ?? id;
  const open = (what: CleanupRuleTemplate | 'empty', button: HTMLElement) => {
    opener.current = button;
    setCreating(what);
  };
  return (
    <section aria-labelledby="cleanup-rules-title">
      <PageHeader id="cleanup-rules-title" title={t('admin.cleanup.rules.title')} />
      <ErrorText error={rules.error} />
      <div className="actions">
        <IconButton icon="plus" label={t('admin.cleanup.rules.create')} aria-haspopup="dialog" onClick={(e) => { open('empty', e.currentTarget); }} />
        {(templates.data ?? []).map((template) => (
          <button key={template.key} type="button" aria-haspopup="dialog" onClick={(e) => { open(template, e.currentTarget); }}>
            {t('admin.cleanup.rules.fromTemplate', { name: t(`admin.cleanup.templates.${template.key}`, { defaultValue: template.key }) })}
          </button>
        ))}
      </div>
      {rules.isSuccess && rules.data.length === 0 && <p>{t('admin.cleanup.rules.empty')}</p>}
      {rules.isSuccess && rules.data.length > 0 && (
        <table>
          <caption className="sr-only">{t('admin.cleanup.rules.title')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.cleanup.editor.name')}</th>
              <th scope="col">{t('admin.cleanup.rules.state')}</th>
              <th scope="col">{t('admin.cleanup.editor.action')}</th>
              <th scope="col">{t('admin.cleanup.editor.scope')}</th>
              <th scope="col">{t('admin.cleanup.editor.libraries')}</th>
              <th scope="col">{t('admin.cleanup.editor.schedule')}</th>
              <th scope="col">{t('admin.cleanup.rules.lastRun')}</th>
            </tr>
          </thead>
          <tbody>
            {rules.data.map((rule) => {
              const run = rule.lastRun;
              return (
                <tr key={rule.id}>
                  <th scope="row">
                    <Link to="/admin/cleanup/rules/$id" params={{ id: rule.id }}>
                      {rule.name}
                    </Link>
                    {!rule.enabled && ` (${t('admin.cleanup.rules.disabled')})`}
                  </th>
                  <td>{ruleState(rule)}</td>
                  <td>{t(`admin.cleanup.actions.${rule.action ?? 'notifyOnly'}`)}</td>
                  <td>{t(`admin.cleanup.scopes.${rule.scope}`)}</td>
                  <td>{rule.libraryIds.map(libraryName).join(', ')}</td>
                  <td>{rule.schedule ?? t('admin.cleanup.rules.defaultSchedule')}</td>
                  <td>
                    {run == null ? (
                      '–'
                    ) : (
                      <Link to="/admin/cleanup/runs/$id" params={{ id: run.id }}>
                        {formatDate(run.startedAt, i18n.language)}: {t(`admin.cleanup.runs.states.${run.state}`)}
                      </Link>
                    )}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      {creating !== null && (
        <CreateRuleDialog
          template={creating === 'empty' ? null : creating}
          libraries={(libraries.data ?? []).filter((l) => l.deletingAt == null && isBrowsableLibrary(l, libraryTypes.data))}
          onClose={() => {
            setCreating(null);
            opener.current?.focus();
          }}
        />
      )}
    </section>
  );
}

/**
 * Anlege-Dialog (H-4): Name (aus der Vorlage übersetzt, nie `rule.name` des Servers), Bibliotheken, Scope passend zum
 * Typ, Aktion nach M-4 vorbelegt. Danach `POST /cleanup/rules` (immer DryRun) und weiter in den Editor.
 */
export function CreateRuleDialog({
  template,
  libraries,
  onClose,
}: {
  readonly template: CleanupRuleTemplate | null;
  readonly libraries: readonly LibraryView[];
  readonly onClose: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const navigate = useNavigate();
  const nameId = useId();
  const scopeId = useId();
  const conditions = draftTree(template?.rule.conditions);
  const disk = usesField(conditions, 'diskFreePercent');
  const [name, setName] = useState(template === null ? '' : t(`admin.cleanup.templates.${template.key}`, { defaultValue: template.key }));
  const [libraryIds, setLibraryIds] = useState<string[]>([]);
  const [scope, setScope] = useState<CleanupScope>(template?.rule.scope ?? 'movie');
  const { coverage, off: arrOff } = useArrCoverage();
  const types = useLibraryTypes();
  const [action, setAction] = useState<CleanupAction>(() => defaultAction([], undefined, disk));
  const selected = libraries.filter((l) => libraryIds.includes(l.id));
  // The library types can arrive after a library was ticked; the scope then fits them on render.
  const fitted = fitScope(scope, selected, types.data);
  const changeLibraries = (ids: string[]) => {
    const next = libraries.filter((l) => ids.includes(l.id));
    setLibraryIds(ids);
    setScope((s) => fitScope(s, next, types.data));
    setAction(defaultAction(next, coverage, disk));
  };
  const create = useMutation({
    mutationFn: async () =>
      unwrap(
        await api.POST('/api/v1/cleanup/rules', {
          body: { ...(template?.rule ?? {}), name: name.trim(), libraryIds, scope: fitted, action },
        }),
      ),
    onSuccess: async (rule) => {
      void client.invalidateQueries({ queryKey: cleanupKeys.rules });
      await navigate({ to: '/admin/cleanup/rules/$id', params: { id: rule.id } });
    },
  });
  const field = fieldOfCode(errorCode(create.error));
  const blocked = actionBlocked(action, selected, coverage, conditions);
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (name.trim() === '' || libraryIds.length === 0 || blocked !== null) return;
    create.mutate();
  };
  const title = template === null ? t('admin.cleanup.create.title') : t('admin.cleanup.create.titleFrom', { name: t(`admin.cleanup.templates.${template.key}`, { defaultValue: template.key }) });
  return (
    <Modal title={title} onClose={onClose}>
      <form onSubmit={submit} aria-label={title}>
        <div className="field">
          <label htmlFor={nameId}>{t('admin.cleanup.editor.name')}</label>
          <input id={nameId} value={name} required maxLength={128} onChange={(e) => { setName(e.target.value); }} />
          {field === 'name' && <ErrorText error={create.error} />}
        </div>
        <LibraryChoice
          libraries={libraries}
          selected={libraryIds}
          onChange={changeLibraries}
          error={libraryIds.length === 0 ? <p className="hint">{t('admin.cleanup.editor.invalid.libraries')}</p> : field === 'libraryIds' ? <ErrorText error={create.error} /> : null}
        />
        <div className="field">
          <label htmlFor={scopeId}>{t('admin.cleanup.editor.scope')}</label>
          <select id={scopeId} value={fitted} onChange={(e) => { setScope(e.target.value as CleanupScope); }}>
            {scopesFor(selected, types.data).map((s) => (
              <option key={s} value={s}>
                {t(`admin.cleanup.scopes.${s}`)}
              </option>
            ))}
          </select>
          {field === 'scope' && <ErrorText error={create.error} />}
        </div>
        <ActionField
          draft={{ action, conditions }}
          libraries={selected}
          coverage={coverage}
          arrOff={arrOff}
          blocked={blocked}
          suggested={template?.rule.action ?? null}
          onChange={setAction}
          error={field === 'action' ? <ErrorText error={create.error} /> : null}
        />
        <p className="hint">{t('admin.cleanup.create.dryRunHint')}</p>
        {field === null && <ErrorText error={create.error} />}
        <div className="actions">
          <IconButton icon="plus" label={t('admin.cleanup.create.submit')} submit disabled={create.isPending || name.trim() === '' || libraryIds.length === 0 || blocked !== null} />
          <IconButton icon="cross" label={t('admin.cleanup.cancel')} onClick={onClose} />
        </div>
      </form>
    </Modal>
  );
}
