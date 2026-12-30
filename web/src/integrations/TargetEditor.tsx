import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useId, useState, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { Tag } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { arrInstancesKey, instanceKind, useReloadWhenArrOff, type ArrInstanceView, type ArrTestResult } from './arrInstances';
import {
  badgeKey,
  fieldOfTargetCode,
  minimumAvailabilities,
  otherQualityOnInstance,
  profileOptions,
  rootOptions,
  seriesTypes,
  tagOptions,
  targetDraftFrom,
  toTargetInput,
  validateTargetDraft,
  type ArrRequestTargetView,
  type MinimumAvailability,
  type SeriesType,
  type TargetBadge,
  type TargetDraft,
  type TargetField,
  type TargetOption,
} from './targets';

function useOptionLabel(tested: boolean) {
  const { t } = useTranslation();
  return (option: TargetOption) => (option.known || !tested ? option.label : t('admin.integrations.targets.missingOption', { value: option.label }));
}

function SelectRow({
  label,
  value,
  disabled,
  options,
  empty,
  error,
  describedBy,
  onChange,
}: {
  readonly label: string;
  readonly value: string;
  readonly disabled: boolean;
  readonly options: readonly { readonly value: string; readonly label: string }[];
  /** Text of the empty choice; without it there is none. */
  readonly empty?: string;
  readonly error: ReactNode;
  readonly describedBy?: string;
  readonly onChange: (value: string) => void;
}) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select id={id} value={value} disabled={disabled} aria-describedby={describedBy} onChange={(e) => { onChange(e.target.value); }}>
        {empty !== undefined && <option value="">{empty}</option>}
        {options.map((o) => (
          <option key={o.value} value={o.value}>
            {o.label}
          </option>
        ))}
      </select>
      {error}
    </div>
  );
}

function TagChoice({
  legend,
  options,
  selected,
  disabled,
  tested,
  error,
  onChange,
}: {
  readonly legend: string;
  readonly options: readonly TargetOption[];
  readonly selected: readonly number[];
  readonly disabled: boolean;
  readonly tested: boolean;
  readonly error: ReactNode;
  readonly onChange: (tags: number[]) => void;
}) {
  const { t } = useTranslation();
  const label = useOptionLabel(tested);
  return (
    <fieldset className="arr-tags" disabled={disabled}>
      <legend>{legend}</legend>
      {options.length === 0 && tested && <p className="hint">{t('admin.integrations.targets.noTags')}</p>}
      {options.map((o) => {
        const id = Number(o.value);
        return (
          <label key={o.value} className="choice">
            <input
              type="checkbox"
              checked={selected.includes(id)}
              onChange={(e) => { onChange(e.target.checked ? [...selected, id] : selected.filter((s) => s !== id)); }}
            />{' '}
            {label(o)}
          </label>
        );
      })}
      {error}
    </fieldset>
  );
}

/** Create and edit form of one request target; profile, root folder and tags come from the last successful test. */
function TargetForm({
  instance,
  target,
  tested,
  onDone,
}: {
  readonly instance: ArrInstanceView;
  readonly target: ArrRequestTargetView | undefined;
  readonly tested: ArrTestResult | undefined;
  readonly onDone: () => void;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [draft, setDraft] = useState<TargetDraft>(() => targetDraftFrom(target));
  const [submitted, setSubmitted] = useState(false);
  const ids = { name: useId(), quality: useId(), isDefault: useId(), isDefaultHint: useId(), needsTest: useId(), seasonFolders: useId(), searchOnAdd: useId(), tagUser: useId(), tagUserHint: useId() };
  const kind = instanceKind(instance);
  const sonarr = kind === 'sonarr';
  const ready = tested !== undefined;
  const label = useOptionLabel(ready);
  const local = validateTargetDraft(draft, kind);
  const set = (patch: Partial<TargetDraft>) => {
    setDraft((d) => ({ ...d, ...patch }));
  };
  const onError = useReloadWhenArrOff();
  const save = useMutation({
    mutationFn: async () => {
      if (target === undefined) {
        const body = toTargetInput(draft, kind, null);
        return unwrap(await api.POST('/api/v1/integrations/arr/{id}/targets', { params: { path: { id: instance.id } }, body }));
      }
      const body = toTargetInput(draft, kind, target.version);
      return unwrap(await api.PUT('/api/v1/integrations/arr/targets/{targetId}', { params: { path: { targetId: target.id } }, body }));
    },
    onSuccess: async () => {
      await queries.invalidateQueries({ queryKey: arrInstancesKey });
      onDone();
    },
    onError,
  });
  const serverField = fieldOfTargetCode(save.error instanceof ApiError ? save.error.problem.code : null);
  const fieldError = (field: TargetField): ReactNode => {
    const own = submitted ? local.find((e) => e.field === field) : undefined;
    if (own !== undefined) return <p className="error">{t(`errors.${own.code}`)}</p>;
    return serverField === field ? <ErrorText error={save.error} /> : null;
  };
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    setSubmitted(true);
    if (local.length > 0) return;
    save.mutate();
  };
  const other = otherQualityOnInstance(instance.targets, draft, target?.id ?? null);
  const profiles = profileOptions(tested, draft.qualityProfileId).map((o) => ({ value: o.value, label: label(o) }));
  const roots = rootOptions(tested, draft.rootFolderPath).map((o) => ({ value: o.value, label: label(o) }));
  const animeProfiles = profileOptions(tested, draft.animeQualityProfileId).map((o) => ({ value: o.value, label: label(o) }));
  const animeRoots = rootOptions(tested, draft.animeRootFolderPath).map((o) => ({ value: o.value, label: label(o) }));
  const needsTest = ready ? undefined : ids.needsTest;
  const title = target === undefined ? t('admin.integrations.targets.createTitle') : t('admin.integrations.targets.editTitle', { name: target.name });
  return (
    <form className="arr-target-form" onSubmit={submit} aria-label={title} noValidate>
      <h4>{title}</h4>
      <div className="field">
        <label htmlFor={ids.name}>{t('admin.integrations.targets.name')}</label>
        <input id={ids.name} value={draft.name} autoComplete="off" onChange={(e) => { set({ name: e.target.value }); }} />
        {fieldError('name')}
      </div>
      <div className="field">
        <label htmlFor={ids.quality}>{t('admin.integrations.targets.quality')}</label>
        <select id={ids.quality} value={draft.is4K ? '4k' : 'standard'} onChange={(e) => { set({ is4K: e.target.value === '4k' }); }}>
          <option value="standard">{t('admin.integrations.targets.qualities.standard')}</option>
          <option value="4k">{t('admin.integrations.targets.qualities.4k')}</option>
        </select>
      </div>
      {other !== null && (
        <p className="hint" role="note">
          {t('admin.integrations.targets.oneQuality', { other: t(`admin.integrations.targets.qualities.${other}`) })}
        </p>
      )}
      <div className="field arr-switch">
        <input
          id={ids.isDefault}
          type="checkbox"
          checked={draft.isDefault}
          aria-describedby={ids.isDefaultHint}
          onChange={(e) => { set({ isDefault: e.target.checked }); }}
        />
        <label htmlFor={ids.isDefault}>{t('admin.integrations.targets.isDefault')}</label>
        <p className="hint" id={ids.isDefaultHint}>
          {t('admin.integrations.targets.isDefaultHint')}
        </p>
      </div>
      {!ready && (
        <p className="hint" id={ids.needsTest}>
          {t('admin.integrations.targets.needsTest')}
        </p>
      )}
      <SelectRow
        label={t('admin.integrations.targets.profile')}
        value={draft.qualityProfileId}
        disabled={!ready}
        options={profiles}
        empty={t('admin.integrations.targets.choose')}
        error={fieldError('qualityProfileId')}
        {...(needsTest === undefined ? {} : { describedBy: needsTest })}
        onChange={(qualityProfileId) => { set({ qualityProfileId }); }}
      />
      <SelectRow
        label={t('admin.integrations.targets.rootFolder')}
        value={draft.rootFolderPath}
        disabled={!ready}
        options={roots}
        empty={t('admin.integrations.targets.choose')}
        error={fieldError('rootFolderPath')}
        {...(needsTest === undefined ? {} : { describedBy: needsTest })}
        onChange={(rootFolderPath) => { set({ rootFolderPath }); }}
      />
      <TagChoice
        legend={t('admin.integrations.targets.tags')}
        options={tagOptions(tested, draft.tags)}
        selected={draft.tags}
        disabled={!ready}
        tested={ready}
        error={fieldError('tags')}
        onChange={(tags) => { set({ tags }); }}
      />
      {sonarr ? (
        <>
          <SelectRow
            label={t('admin.integrations.targets.seriesType')}
            value={draft.seriesType}
            disabled={false}
            options={seriesTypes.map((s) => ({ value: s, label: t(`admin.integrations.targets.seriesTypes.${s}`) }))}
            error={fieldError('seriesType')}
            onChange={(value) => { set({ seriesType: value as SeriesType }); }}
          />
          <div className="field arr-switch">
            <input id={ids.seasonFolders} type="checkbox" checked={draft.seasonFolders} onChange={(e) => { set({ seasonFolders: e.target.checked }); }} />
            <label htmlFor={ids.seasonFolders}>{t('admin.integrations.targets.seasonFolders')}</label>
          </div>
          <SelectRow
            label={t('admin.integrations.targets.animeProfile')}
            value={draft.animeQualityProfileId}
            disabled={!ready}
            options={animeProfiles}
            empty={t('admin.integrations.targets.sameAsAbove')}
            error={null}
            onChange={(animeQualityProfileId) => { set({ animeQualityProfileId }); }}
          />
          <SelectRow
            label={t('admin.integrations.targets.animeRootFolder')}
            value={draft.animeRootFolderPath}
            disabled={!ready}
            options={animeRoots}
            empty={t('admin.integrations.targets.sameAsAbove')}
            error={null}
            onChange={(animeRootFolderPath) => { set({ animeRootFolderPath }); }}
          />
          <TagChoice
            legend={t('admin.integrations.targets.animeTags')}
            options={tagOptions(tested, draft.animeTags)}
            selected={draft.animeTags}
            disabled={!ready}
            tested={ready}
            error={null}
            onChange={(animeTags) => { set({ animeTags }); }}
          />
        </>
      ) : (
        <SelectRow
          label={t('admin.integrations.targets.minimumAvailability')}
          value={draft.minimumAvailability}
          disabled={false}
          options={minimumAvailabilities.map((m) => ({ value: m, label: t(`admin.integrations.targets.availabilities.${m}`) }))}
          error={fieldError('minimumAvailability')}
          onChange={(value) => { set({ minimumAvailability: value as MinimumAvailability }); }}
        />
      )}
      <div className="field arr-switch">
        <input id={ids.searchOnAdd} type="checkbox" checked={draft.searchOnAdd} onChange={(e) => { set({ searchOnAdd: e.target.checked }); }} />
        <label htmlFor={ids.searchOnAdd}>{t('admin.integrations.targets.searchOnAdd')}</label>
      </div>
      <div className="field arr-switch">
        <input
          id={ids.tagUser}
          type="checkbox"
          checked={draft.tagRequestsWithUser}
          aria-describedby={ids.tagUserHint}
          onChange={(e) => { set({ tagRequestsWithUser: e.target.checked }); }}
        />
        <label htmlFor={ids.tagUser}>{t('admin.integrations.targets.tagRequestsWithUser')}</label>
        <p id={ids.tagUserHint} className="hint">{t('admin.integrations.targets.tagRequestsWithUserHint')}</p>
      </div>
      {serverField === null && <ErrorText error={save.error} />}
      <div className="actions">
        <IconButton icon="save" label={t('admin.integrations.targets.save')} submit disabled={save.isPending} />
        <IconButton icon="cross" label={t('actions.cancel')} onClick={onDone} />
      </div>
    </form>
  );
}

export function TargetBadges({ badges }: { readonly badges: readonly TargetBadge[] }) {
  const { t } = useTranslation();
  return (
    <>
      {badges.map((badge) => (
        <Tag key={badge.quality} tone={badge.isDefault ? 'ok' : 'info'}>
          {t(badgeKey(badge))}
        </Tag>
      ))}
    </>
  );
}

function TargetItem({ target, onEdit }: { readonly target: ArrRequestTargetView; readonly onEdit: () => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const remove = useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/integrations/arr/targets/{targetId}', { params: { path: { targetId: target.id } } }));
    },
    onSettled: () => queries.invalidateQueries({ queryKey: arrInstancesKey }),
  });
  return (
    <li className="arr-target">
      <span className="arr-target-name">{target.name}</span> <TargetBadges badges={[{ quality: target.is4K ? '4k' : 'standard', isDefault: target.isDefault }]} /> <code>{target.rootFolderPath}</code>
      {target.warnings.map((code) => (
        <p key={code} className="hint">
          <Tag tone="warn">{t(`errors.${code}`, { defaultValue: code })}</Tag>
        </p>
      ))}
      <div className="actions">
        <IconButton icon="edit" label={t('admin.integrations.targets.editFor', { name: target.name })} onClick={onEdit} />
        <ConfirmButton
          icon="trash"
          text={t('admin.integrations.delete')}
          label={t('admin.integrations.targets.deleteFor', { name: target.name })}
          confirmLabel={t('admin.integrations.targets.confirmDelete', { name: target.name })}
          busy={remove.isPending}
          onConfirm={() => { remove.mutate(); }}
        />
      </div>
      <ErrorText error={remove.error} />
    </li>
  );
}

/** The targets of an instance in its edit dialog: list, add, edit, delete. */
export function TargetSection({ instance, tested }: { readonly instance: ArrInstanceView; readonly tested: ArrTestResult | undefined }) {
  const { t } = useTranslation();
  const headingId = useId();
  const [editing, setEditing] = useState<ArrRequestTargetView | 'new' | null>(null);
  return (
    <section className="arr-targets" aria-labelledby={headingId}>
      <h4 id={headingId}>{t('admin.integrations.targets.title')}</h4>
      {instance.targets.length === 0 ? (
        <p>{t('admin.integrations.targets.none')}</p>
      ) : (
        <ul className="plain-list">
          {instance.targets.map((target) => (
            <TargetItem key={target.id} target={target} onEdit={() => { setEditing(target); }} />
          ))}
        </ul>
      )}
      {editing === null ? (
        <IconButton icon="plus" label={t('admin.integrations.targets.add')} onClick={() => { setEditing('new'); }} />
      ) : (
        <TargetForm
          key={editing === 'new' ? 'new' : editing.id}
          instance={instance}
          target={editing === 'new' ? undefined : editing}
          tested={tested}
          onDone={() => { setEditing(null); }}
        />
      )}
    </section>
  );
}
