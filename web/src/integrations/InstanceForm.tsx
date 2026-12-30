import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import {
  arrInstancesKey,
  arrKinds,
  draftFrom,
  duplicateRows,
  isDirty,
  mappingRow,
  maxPathMappings,
  toArrInput,
  type ArrDraft,
  type ArrInstanceView,
  type MappingRow,
  useArrInstances,
  useReloadWhenArrOff,
} from './arrInstances';
import { TargetSection } from './TargetEditor';
import { TestButton, TestResult, useConnectionTest } from './TestResult';

export type ArrInstanceCreated = components['schemas']['ArrInstanceCreated'];

function MappingRows({
  rows,
  duplicates,
  onChange,
}: {
  readonly rows: readonly MappingRow[];
  readonly duplicates: ReadonlySet<number>;
  readonly onChange: (rows: readonly MappingRow[]) => void;
}) {
  const { t } = useTranslation();
  const base = useId();
  const update = (key: number, patch: Partial<MappingRow>) => {
    onChange(rows.map((row) => (row.key === key ? { ...row, ...patch } : row)));
  };
  return (
    <fieldset className="arr-mappings">
      <legend>{t('admin.integrations.pathMappings')}</legend>
      <p className="hint" id={`${base}-hint`}>
        {t('admin.integrations.pathMappingsHint')}
      </p>
      {rows.length === 0 && <p>{t('admin.integrations.noMappings')}</p>}
      {rows.map((row, index) => {
        const n = index + 1;
        const duplicate = duplicates.has(row.key);
        const fromId = `${base}-from-${String(row.key)}`;
        const toId = `${base}-to-${String(row.key)}`;
        const errorId = `${base}-dup-${String(row.key)}`;
        return (
          <div className="arr-mapping" key={row.key}>
            <div className="field">
              <label htmlFor={fromId}>{t('admin.integrations.arrPathN', { n })}</label>
              <input
                id={fromId}
                value={row.from}
                placeholder="/tv"
                aria-invalid={duplicate}
                aria-describedby={duplicate ? `${errorId} ${base}-hint` : `${base}-hint`}
                onChange={(e) => { update(row.key, { from: e.target.value }); }}
              />
            </div>
            <span aria-hidden="true">{'\u2192'}</span>
            <div className="field">
              <label htmlFor={toId}>{t('admin.integrations.localPathN', { n })}</label>
              <input id={toId} value={row.to} placeholder="/media/tv" onChange={(e) => { update(row.key, { to: e.target.value }); }} />
            </div>
            <IconButton
              icon="cross"
              tipAlign="end"
              label={t('admin.integrations.removeMappingN', { n })}
              onClick={() => { onChange(rows.filter((r) => r.key !== row.key)); }}
            />
            {duplicate && (
              <p className="error" id={errorId}>
                {t('admin.integrations.duplicatePath')}
              </p>
            )}
          </div>
        );
      })}
      {rows.length < maxPathMappings ? (
        <IconButton icon="plus" label={t('admin.integrations.addMapping')} onClick={() => { onChange([...rows, mappingRow()]); }} />
      ) : (
        <p className="hint">{t('admin.integrations.maxMappings', { max: maxPathMappings })}</p>
      )}
    </fieldset>
  );
}

/** Create and edit form of one *arr instance; the kind is fixed after creation. */
export function InstanceForm({
  instance,
  onCreated,
  onSaved,
  onCancel,
}: {
  readonly instance: ArrInstanceView | undefined;
  readonly onCreated: (created: ArrInstanceCreated) => void;
  readonly onSaved: (saved: ArrInstanceView) => void;
  readonly onCancel: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [draft, setDraft] = useState<ArrDraft>(() => draftFrom(instance));
  const ids = { kind: useId(), name: useId(), url: useId(), urlHint: useId(), key: useId(), keyHint: useId(), remove: useId(), removeHint: useId(), testHint: useId() };
  const test = useConnectionTest(instance?.id ?? '');
  const instances = useArrInstances();
  // The page keeps the instance it opened; targets saved here arrive only through the refetched list.
  const live = instance === undefined ? undefined : (instances.data?.find((i) => i.id === instance.id) ?? instance);
  const duplicates = duplicateRows(draft.mappings);
  const dirty = instance !== undefined && isDirty(draft, instance);
  const set = (patch: Partial<ArrDraft>) => {
    setDraft((d) => ({ ...d, ...patch }));
    test.reset();
  };
  const onError = useReloadWhenArrOff();
  const save = useMutation({
    mutationFn: async () => {
      const body = toArrInput(draft, instance !== undefined);
      if (instance === undefined) return { created: unwrap(await api.POST('/api/v1/integrations/arr', { body })) };
      return { saved: unwrap(await api.PUT('/api/v1/integrations/arr/{id}', { params: { path: { id: instance.id } }, body })) };
    },
    onSuccess: async (result) => {
      await queries.invalidateQueries({ queryKey: arrInstancesKey });
      if ('created' in result) onCreated(result.created);
      else onSaved(result.saved);
    },
    onError,
  });
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (duplicates.size > 0) return;
    save.mutate();
  };
  const title = instance === undefined ? t('admin.integrations.createTitle') : t('admin.integrations.editTitle', { name: instance.name });
  const tested = test.data?.success === true ? test.data : undefined;
  return (
    <div className="card arr-dialog">
      <form onSubmit={submit} aria-label={title}>
        <h3>{title}</h3>
        <div className="field">
          <label htmlFor={ids.kind}>{t('admin.integrations.kind')}</label>
          <select
            id={ids.kind}
            value={draft.kind}
            disabled={instance !== undefined}
            onChange={(e) => { set({ kind: e.target.value as ArrDraft['kind'] }); }}
          >
            {arrKinds.map((kind) => (
              <option key={kind} value={kind}>
                {t(`admin.integrations.kinds.${kind}`)}
              </option>
            ))}
          </select>
        </div>
        <div className="field">
          <label htmlFor={ids.name}>{t('admin.integrations.name')}</label>
          <input id={ids.name} value={draft.name} required maxLength={200} autoComplete="off" onChange={(e) => { set({ name: e.target.value }); }} />
        </div>
        <div className="field">
          <label htmlFor={ids.url}>{t('admin.integrations.baseUrl')}</label>
          <input
            id={ids.url}
            type="url"
            value={draft.baseUrl}
            required
            maxLength={2000}
            autoComplete="off"
            placeholder={draft.kind === 'radarr' ? 'http://radarr:7878' : 'http://sonarr:8989'}
            aria-describedby={ids.urlHint}
            onChange={(e) => { set({ baseUrl: e.target.value }); }}
          />
          <p className="hint" id={ids.urlHint}>
            {t('admin.integrations.baseUrlHint')}
          </p>
        </div>
        <div className="field">
          <label htmlFor={ids.key}>{t('admin.integrations.apiKey')}</label>
          <input
            id={ids.key}
            type="password"
            value={draft.apiKey}
            required={instance === undefined}
            maxLength={200}
            autoComplete="off"
            aria-describedby={ids.keyHint}
            onChange={(e) => { set({ apiKey: e.target.value }); }}
          />
          <p className="hint" id={ids.keyHint}>
            {instance === undefined ? t('admin.integrations.apiKeyHint') : t('admin.integrations.apiKeyKeepHint')}
          </p>
        </div>
        <MappingRows rows={draft.mappings} duplicates={duplicates} onChange={(mappings) => { set({ mappings }); }} />
        <div className="field arr-switch">
          <input
            id={ids.remove}
            type="checkbox"
            checked={draft.removeEntryAfterDelete}
            aria-describedby={ids.removeHint}
            onChange={(e) => { set({ removeEntryAfterDelete: e.target.checked }); }}
          />
          <label htmlFor={ids.remove}>{t('admin.integrations.removeEntry')}</label>
          <p className="hint" id={ids.removeHint}>
            {t('admin.integrations.removeEntryHint')}
          </p>
        </div>
        <ErrorText error={save.error} />
        <div className="actions">
          <IconButton icon="save" label={t('admin.integrations.save')} submit disabled={save.isPending} />
          {instance !== undefined && (
            <TestButton
              name={instance.name}
              pending={test.isPending}
              disabled={dirty}
              {...(dirty ? { describedBy: ids.testHint } : {})}
              onTest={() => { test.mutate(); }}
            />
          )}
          <IconButton icon="cross" label={t('actions.cancel')} onClick={onCancel} />
        </div>
        {dirty && (
          <p className="hint" id={ids.testHint}>
            {t('admin.integrations.testSavedOnly')}
          </p>
        )}
        {instance !== undefined && <TestResult result={test.data} error={test.error} />}
      </form>
      {live === undefined ? (
        <p className="hint">{t('admin.integrations.targets.afterSave')}</p>
      ) : (
        <TargetSection instance={live} tested={tested} />
      )}
    </div>
  );
}
