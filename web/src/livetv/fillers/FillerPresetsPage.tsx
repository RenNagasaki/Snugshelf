import { useId, useState, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/problem';
import { PageHeader } from '../../ui/blocks';
import { ErrorText, Notice } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { isFillerLibrary, useLibraries, useLibraryTypes, type LibraryTypes, type LibraryView } from '../../ui/libraries';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import { useClipTags, useCreatePreset, useDeletePreset, useFillerPresets, useLiveTvOptions, usePutPreset } from '../api';
import { useChannelEvents } from '../events';
import { fieldOf } from '../fieldErrors';
import '../livetv.css';
import { fillerConditions, fillerOrders, fillerRoles, midRollModes, type FillerPresetView } from '../model';
import './fillers.css';
import { VisiblePart } from './labels';
import { fromView, newPresetForm, serverFieldKey, takesCondition, toInput, validate, withRole, type PresetForm } from './presetForm';

const versionConflict = 'filler_preset.version_conflict';

type Editing = { readonly kind: 'new'; readonly round: number } | { readonly kind: 'edit'; readonly preset: FillerPresetView };

/** Filler libraries the caller can use for a preset (not being deleted). */
function clipLibraries(libraries: readonly LibraryView[] | undefined, types: LibraryTypes | undefined): LibraryView[] {
  return (libraries ?? []).filter((l) => isFillerLibrary(l, types) && l.deletingAt === null);
}

/**
 * Filler presets `/livetv/fillers`: the presets the caller may edit, an editor for one of them and, with the create
 * right of `GET /livetv/options`, for a new one.
 */
export function FillerPresetsPage() {
  const { t } = useTranslation();
  useChannelEvents();
  const options = useLiveTvOptions();
  const presets = useFillerPresets();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const [editing, setEditing] = useState<Editing | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const canCreate = options.data?.canCreateChannels === true;
  const editable = presets.data?.filter((p) => p.canEdit) ?? [];
  const usable = clipLibraries(libraries.data, types.data);
  const { refetch } = presets;

  const open = (next: Editing) => {
    setNotice(null);
    setEditing(next);
  };

  return (
    <section className="livetv" data-page="livetv-fillers">
      <PageHeader
        title={t('livetv.pages.fillers')}
        lead={t('livetvFiller.lead')}
        actions={
          canCreate ? (
            <IconButton icon="plus" label={t('livetvFiller.newPreset')} onClick={() => { open({ kind: 'new', round: editing?.kind === 'new' ? editing.round + 1 : 0 }); }} />
          ) : undefined
        }
      />
      {notice !== null && <Notice>{notice}</Notice>}
      {presets.isPending ? (
        <Skeleton>
          <ListBones />
        </Skeleton>
      ) : presets.isError ? (
        <ErrorText error={presets.error} />
      ) : editable.length === 0 ? (
        <p className="livetv-empty">{t('livetvFiller.empty')}</p>
      ) : (
        <ul className="livetv-list" aria-label={t('livetvFiller.presets')}>
          {editable.map((preset) => (
            <li key={preset.id} className="livetv-row livetv-preset-row">
              <button type="button" className="link livetv-preset-name" onClick={() => { open({ kind: 'edit', preset }); }}>
                <VisiblePart translate={(name) => t('livetvFiller.editNamed', { name })} visible={preset.name} />
              </button>
              <span className="livetv-preset-meta">
                <PresetSummary preset={preset} libraries={usable} />
              </span>
            </li>
          ))}
        </ul>
      )}
      {editing !== null && (
        <PresetEditor
          key={editing.kind === 'new' ? `new-${String(editing.round)}` : editing.preset.id}
          initial={editing.kind === 'new' ? null : editing.preset}
          presets={presets.data}
          refetchPresets={async () => (await refetch()).data}
          libraries={usable}
          onClose={() => { setEditing(null); }}
          onDeleted={(name) => {
            setEditing(null);
            setNotice(t('livetvFiller.deleted', { name }));
          }}
        />
      )}
    </section>
  );
}

function PresetSummary({ preset, libraries }: { readonly preset: FillerPresetView; readonly libraries: readonly LibraryView[] }) {
  const { t } = useTranslation();
  const parts = [t(`livetvFiller.roles.${preset.role}`)];
  if (preset.clipLibraryId !== null) {
    const library = libraries.find((l) => l.id === preset.clipLibraryId);
    parts.push(library === undefined ? t('livetvFiller.source.libraryMissing') : t('livetvFiller.source.library', { name: library.name }));
  }
  if (preset.clipTag !== null) parts.push(t('livetvFiller.source.tag', { tag: preset.clipTag }));
  return <>{parts.join(' \u00b7 ')}</>;
}

/**
 * Editor of one preset. The view it opened with is the baseline: the form diffs against it and the PUT sends its
 * `version`; a save replaces it with the response. A refetch never replaces it, a newer foreign version only shows
 * the notice with the reload action.
 */
function PresetEditor({
  initial,
  presets,
  refetchPresets,
  libraries,
  onClose,
  onDeleted,
}: {
  readonly initial: FillerPresetView | null;
  readonly presets: readonly FillerPresetView[] | undefined;
  readonly refetchPresets: () => Promise<readonly FillerPresetView[] | undefined>;
  readonly libraries: readonly LibraryView[];
  readonly onClose: () => void;
  readonly onDeleted: (name: string) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const [baseline, setBaseline] = useState<FillerPresetView | null>(initial);
  const [form, setForm] = useState<PresetForm>(() => (initial === null ? newPresetForm : fromView(initial)));
  const [attempted, setAttempted] = useState(false);
  const [status, setStatus] = useState<'created' | 'saved' | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [ownVersion, setOwnVersion] = useState<string | null>(null);
  const create = useCreatePreset();
  const put = usePutPreset();
  const remove = useDeletePreset();
  const save = baseline === null ? create : put;
  const tags = useClipTags(form.clipLibraryId === '' ? undefined : form.clipLibraryId);

  const live = baseline === null ? undefined : presets?.find((p) => p.id === baseline.id);
  const changed =
    baseline !== null &&
    live !== undefined &&
    !save.isPending &&
    String(live.version) !== ownVersion &&
    Number(live.version) > Number(baseline.version);
  const conflict = save.error instanceof ApiError && save.error.problem.code === versionConflict;
  const clientError = attempted ? validate(form) : null;
  const serverField = fieldOf(save.error);
  const serverKey = serverField === null ? null : serverFieldKey(serverField);
  const dirty = baseline === null || JSON.stringify(toInput(form)) !== JSON.stringify(toInput(fromView(baseline)));
  const storedLibrary = baseline?.clipLibraryId ?? null;
  const libraryMissing = storedLibrary !== null && !libraries.some((l) => l.id === storedLibrary);

  const apply = (view: FillerPresetView, next: 'created' | 'saved') => {
    setOwnVersion(String(view.version));
    setBaseline(view);
    setForm(fromView(view));
    setAttempted(false);
    setStatus(next);
  };

  const change = (next: PresetForm) => {
    setForm(next);
    setStatus(null);
    if (serverField !== null) save.reset();
  };

  const reload = async () => {
    if (baseline === null) return;
    const fresh = (await refetchPresets())?.find((p) => p.id === baseline.id);
    if (fresh === undefined) return;
    setBaseline(fresh);
    setForm(fromView(fresh));
    setAttempted(false);
    setStatus(null);
    put.reset();
  };

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    setAttempted(true);
    if (validate(form) !== null) return;
    if (baseline === null) {
      create.mutate(toInput(form), { onSuccess: (view) => { apply(view, 'created'); } });
    } else {
      put.mutate({ id: baseline.id, body: toInput(form, baseline.version) }, { onSuccess: (view) => { apply(view, 'saved'); } });
    }
  };

  /** Error text of `field`: the client rule first, then a server 400 naming it. */
  const errorOf = (field: string): string | null => {
    if (clientError?.field === field) return t(clientError.key);
    if (serverField === field && serverKey !== null) return t(serverKey);
    return null;
  };
  const fieldProps = (field: string) => {
    const error = errorOf(field);
    return {
      id: `${id}-${field}`,
      'aria-invalid': error === null ? undefined : true,
      'aria-describedby': error === null ? undefined : `${id}-${field}-error`,
    };
  };
  const fieldError = (field: string) => {
    const error = errorOf(field);
    return error === null ? null : (
      <p id={`${id}-${field}-error`} className="error">
        {error}
      </p>
    );
  };

  const midRoll = form.role === 'midRoll';
  const conditions = takesCondition(form.role) ? fillerConditions : (['always'] as const);
  const suggestions = tags.data ?? [];

  return (
    <section className="card livetv-preset-editor" aria-labelledby={`${id}-title`}>
      <div className="card-head">
        <h3 id={`${id}-title`}>{baseline === null ? t('livetvFiller.form.newTitle') : t('livetvFiller.form.editTitle', { name: baseline.name })}</h3>
        <IconButton icon="cross" label={t('livetvFiller.form.close')} tip="below" tipAlign="end" onClick={onClose} />
      </div>
      {changed && (
        <div className="livetv-preset-changed" role="status">
          <p>{t('livetvFiller.form.changed')}</p>
          <IconButton icon="refresh" label={t('livetvFiller.form.reload')} onClick={() => void reload()} />
        </div>
      )}
      <form noValidate onSubmit={submit}>
        <Row label={t('livetvFiller.form.name')} htmlFor={`${id}-name`}>
          <input {...fieldProps('name')} value={form.name} onChange={(e) => { change({ ...form, name: e.target.value }); }} />
          {fieldError('name')}
        </Row>
        <Row label={t('livetvFiller.form.role')} htmlFor={`${id}-role`}>
          <select {...fieldProps('role')} value={form.role} onChange={(e) => { change(withRole(form, e.target.value as PresetForm['role'])); }}>
            {fillerRoles.map((role) => (
              <option key={role} value={role}>
                {t(`livetvFiller.roles.${role}`)}
              </option>
            ))}
          </select>
          {fieldError('role')}
        </Row>
        <Row label={t('livetvFiller.form.condition')} htmlFor={`${id}-condition`}>
          <select
            {...fieldProps('condition')}
            value={form.condition}
            onChange={(e) => { change({ ...form, condition: e.target.value as PresetForm['condition'] }); }}
          >
            {conditions.map((condition) => (
              <option key={condition} value={condition}>
                {t(`livetvFiller.conditions.${condition}`)}
              </option>
            ))}
          </select>
          {!takesCondition(form.role) && <p className="hint">{t('livetvFiller.form.conditionFixed')}</p>}
          {fieldError('condition')}
        </Row>
        {midRoll && (
          <>
            <Row label={t('livetvFiller.form.midRollMode')} htmlFor={`${id}-midRollMode`}>
              <select
                {...fieldProps('midRollMode')}
                value={form.midRollMode}
                onChange={(e) => { change({ ...form, midRollMode: e.target.value as PresetForm['midRollMode'] }); }}
              >
                {midRollModes.map((mode) => (
                  <option key={mode} value={mode}>
                    {t(`livetvFiller.midRollModes.${mode}`)}
                  </option>
                ))}
              </select>
              {fieldError('midRollMode')}
            </Row>
            <Row label={t('livetvFiller.form.interval')} htmlFor={`${id}-intervalMinutes`}>
              <input
                {...fieldProps('intervalMinutes')}
                type="number"
                inputMode="numeric"
                value={form.intervalMinutes}
                onChange={(e) => { change({ ...form, intervalMinutes: e.target.value }); }}
              />
              <p className="hint">{t('livetvFiller.form.intervalHint')}</p>
              {fieldError('intervalMinutes')}
            </Row>
          </>
        )}
        <Row label={t('livetvFiller.form.spacing')} htmlFor={`${id}-minSpacingMinutes`}>
          <input
            {...fieldProps('minSpacingMinutes')}
            type="number"
            inputMode="numeric"
            value={form.minSpacingMinutes}
            onChange={(e) => { change({ ...form, minSpacingMinutes: e.target.value }); }}
          />
          <p className="hint">{t('livetvFiller.form.spacingHint')}</p>
          {fieldError('minSpacingMinutes')}
        </Row>
        <Row label={t('livetvFiller.form.clipCount')} htmlFor={`${id}-clipCount`}>
          <input
            {...fieldProps('clipCount')}
            type="number"
            inputMode="numeric"
            value={form.clipCount}
            onChange={(e) => { change({ ...form, clipCount: e.target.value }); }}
          />
          {fieldError('clipCount')}
        </Row>
        <Row label={t('livetvFiller.form.order')} htmlFor={`${id}-order`}>
          <select {...fieldProps('order')} value={form.order} onChange={(e) => { change({ ...form, order: e.target.value as PresetForm['order'] }); }}>
            {fillerOrders.map((order) => (
              <option key={order} value={order}>
                {t(`livetvFiller.orders.${order}`)}
              </option>
            ))}
          </select>
        </Row>
        <Row label={t('livetvFiller.form.library')} htmlFor={`${id}-clipLibraryId`}>
          <select {...fieldProps('clipLibraryId')} value={form.clipLibraryId} onChange={(e) => { change({ ...form, clipLibraryId: e.target.value }); }}>
            <option value="">{t('livetvFiller.form.noLibrary')}</option>
            {libraries.map((library) => (
              <option key={library.id} value={library.id}>
                {library.name}
              </option>
            ))}
            {libraryMissing && <option value={storedLibrary}>{t('livetvFiller.source.libraryMissing')}</option>}
          </select>
          {libraryMissing && <p className="hint livetv-preset-warning">{t('livetvFiller.form.libraryMissing')}</p>}
          {fieldError('clipLibraryId')}
        </Row>
        <Row label={t('livetvFiller.form.tag')} htmlFor={`${id}-clipTag`}>
          <input {...fieldProps('clipTag')} list={`${id}-tags`} value={form.clipTag} onChange={(e) => { change({ ...form, clipTag: e.target.value }); }} />
          <datalist id={`${id}-tags`}>
            {suggestions.map((s) => (
              <option key={s.tag} value={s.tag} />
            ))}
          </datalist>
          <p className="hint">{t('livetvFiller.form.sourceHint')}</p>
          {fieldError('clipTag')}
        </Row>
        {save.error !== null && serverKey === null && <ErrorText error={save.error} />}
        {status !== null && <Notice>{t(status === 'created' ? 'livetvFiller.form.created' : 'livetvFiller.form.saved')}</Notice>}
        <div className="actions">
          <IconButton icon={baseline === null ? 'plus' : 'save'} label={baseline === null ? t('livetvFiller.form.create') : t('livetvFiller.form.save')} submit disabled={save.isPending || !dirty} />
          {conflict && !changed && (
            <IconButton icon="refresh" label={t('livetvFiller.form.reload')} onClick={() => void reload()} />
          )}
        </div>
      </form>
      {baseline !== null &&
        (confirmDelete ? (
          <DeleteConfirm
            name={baseline.name}
            busy={remove.isPending}
            onConfirm={() => {
              remove.mutate(baseline.id, { onSuccess: () => { onDeleted(baseline.name); } });
            }}
            onCancel={() => {
              setConfirmDelete(false);
              remove.reset();
            }}
          />
        ) : (
          <div className="actions">
            <IconButton icon="trash" tone="danger" label={t('livetvFiller.form.delete')} onClick={() => { setConfirmDelete(true); }} />
          </div>
        ))}
      <ErrorText error={remove.error} />
    </section>
  );
}

function Row({ label, htmlFor, children }: { readonly label: string; readonly htmlFor: string; readonly children: ReactNode }) {
  return (
    <div className="field">
      <label htmlFor={htmlFor}>{label}</label>
      {children}
    </div>
  );
}

function DeleteConfirm({
  name,
  busy,
  onConfirm,
  onCancel,
}: {
  readonly name: string;
  readonly busy: boolean;
  readonly onConfirm: () => void;
  readonly onCancel: () => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  return (
    <div className="confirm" role="group" aria-labelledby={id}>
      <p id={id}>{t('livetvFiller.form.deleteQuestion', { name })}</p>
      <div className="actions">
        <button type="button" className="danger" disabled={busy} onClick={onConfirm}>
          {t('livetvFiller.form.deleteConfirm')}
        </button>
        <IconButton icon="cross" label={t('livetvFiller.form.cancel')} onClick={onCancel} />
      </div>
    </div>
  );
}
