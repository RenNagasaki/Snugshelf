import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { FieldRow } from '../channels/editorParts';
import { fillerRoles, scheduleOrders, schedulePlayModes, scheduleSourceKinds, type FillerPresetView, type FillerRole } from '../model';
import {
  allDays,
  move,
  newEntry,
  scheduleLimits,
  withKind,
  withOrder,
  withPlayMode,
  withSource,
  type BlockForm,
  type EntryForm,
  type FillerForm,
} from './scheduleForm';
import { SourcePicker } from './SourcePicker';

/** What every part of the editor needs besides its own slice of the form. */
export interface EditorContext {
  /** Presets the channel may use: the channel owner's (the server accepts no other new filler). */
  readonly ownerPresets: readonly FillerPresetView[];
  /** Every preset the caller can list, for the names of kept foreign fillers. */
  readonly allPresets: readonly FillerPresetView[];
  /** Whether the caller owns the channel (playlists are the owner's own). */
  readonly isOwner: boolean;
  readonly timeZone: string;
  readonly hasRoundStarts: boolean;
  readonly messageAt: (path: string) => string | null;
}

/** Message of the first of `paths` that has one. */
const firstMessage = (context: EditorContext, ...paths: readonly string[]) => {
  for (const path of paths) {
    const message = context.messageAt(path);
    if (message !== null) return message;
  }
  return null;
};

function ErrorLine({ message }: { readonly message: string | null }) {
  if (message === null) return null;
  return (
    <p className="error" role="alert">
      {message}
    </p>
  );
}

/**
 * One preset per role for a scope (`fillers` channel-wide or `blocks[i].fillers`). A stored filler whose preset is
 * not among the owner's presets of that role is kept as it is and can only be removed (the server keeps it only there).
 */
export function FillerSet({
  scope,
  legend,
  fillers,
  onChange,
  context,
}: {
  readonly scope: string;
  readonly legend: string;
  readonly fillers: readonly FillerForm[];
  readonly onChange: (fillers: FillerForm[]) => void;
  readonly context: EditorContext;
}) {
  const { t } = useTranslation();
  const setRole = (role: FillerRole, presetId: string) => {
    const rest = fillers.filter((f) => f.role !== role);
    const index = fillers.findIndex((f) => f.role === role);
    if (presetId === '') {
      onChange(rest);
      return;
    }
    const next = { role, fillerPresetId: presetId };
    onChange(index < 0 ? [...fillers, next] : fillers.map((f, i) => (i === index ? next : f)));
  };
  return (
    <fieldset className="livetv-fillers">
      <legend>{legend}</legend>
      {fillerRoles.map((role) => {
        const index = fillers.findIndex((f) => f.role === role);
        const current = index < 0 ? undefined : fillers[index];
        const choices = context.ownerPresets.filter((p) => p.role === role);
        const path = `${scope}[${String(index)}]`;
        const error = index < 0 ? null : firstMessage(context, `${path}.fillerPresetId`, `${path}.role`, path);
        const needsRounds = current !== undefined && !context.hasRoundStarts && (role === 'tail' || role === 'ident');
        const hint = needsRounds ? t(`livetv.schedule.needsRoundStarts.${role}`) : undefined;
        if (current !== undefined && !choices.some((p) => p.id === current.fillerPresetId)) {
          const known = context.allPresets.find((p) => p.id === current.fillerPresetId);
          return (
            <div key={role} className="field livetv-foreign-filler" data-role={role}>
              <span>{t(`livetv.schedule.roles.${role}`)}</span>
              <span>
                {known === undefined ? t('livetv.schedule.foreignPreset') : t('livetv.schedule.foreignPresetNamed', { name: known.name })}
              </span>
              <button type="button" onClick={() => { setRole(role, ''); }}>
                {t('livetv.schedule.removePreset', { role: t(`livetv.schedule.roles.${role}`) })}
              </button>
              {hint !== undefined && <p className="hint">{hint}</p>}
              <ErrorLine message={error} />
            </div>
          );
        }
        return (
          <FieldRow key={role} label={t(`livetv.schedule.roles.${role}`)} error={error} hint={hint}>
            {(props) => (
              <select {...props} value={current?.fillerPresetId ?? ''} onChange={(e) => { setRole(role, e.target.value); }}>
                <option value="">{t('livetv.schedule.noFiller')}</option>
                {choices.map((p) => (
                  <option key={p.id} value={p.id}>
                    {p.name}
                  </option>
                ))}
              </select>
            )}
          </FieldRow>
        );
      })}
    </fieldset>
  );
}

function EntryEditor({
  entry,
  path,
  index,
  count,
  onChange,
  onRemove,
  onMove,
  context,
}: {
  readonly entry: EntryForm;
  readonly path: string;
  readonly index: number;
  readonly count: number;
  readonly onChange: (entry: EntryForm) => void;
  readonly onRemove: () => void;
  readonly onMove: (by: number) => void;
  readonly context: EditorContext;
}) {
  const { t } = useTranslation();
  const [picking, setPicking] = useState(false);
  const readOnly = entry.sourceForbidden;
  const at = (field: string) => context.messageAt(`${path}.${field}`);
  const sourceError = firstMessage(context, `${path}.sourceItemId`, `${path}.sourcePlaylistId`);
  const legend = t('livetv.schedule.entryLegend', { n: index + 1 });
  return (
    <fieldset className="livetv-entry" aria-label={legend}>
      <legend>{entry.sourceTitle === null ? legend : `${legend}: ${entry.customTitle.trim() === '' ? entry.sourceTitle : entry.customTitle}`}</legend>
      {readOnly && (
        <p className="livetv-warning" role="note">
          {t('livetv.schedule.sourceForbidden')}
        </p>
      )}
      <ErrorLine message={firstMessage(context, path, `${path}.id`)} />
      <FieldRow label={t('livetv.schedule.kind')} error={at('sourceKind')} hint={context.isOwner ? undefined : t('livetv.schedule.playlistOwnerOnly')}>
        {(props) => (
          <select {...props} disabled={readOnly} value={entry.sourceKind} onChange={(e) => { onChange(withKind(entry, e.target.value as EntryForm['sourceKind'])); setPicking(false); }}>
            {scheduleSourceKinds.map((kind) => (
              <option key={kind} value={kind} disabled={kind === 'playlist' && !context.isOwner}>
                {t(`livetv.schedule.kinds.${kind}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <div className="field livetv-source">
        <span>{t('livetv.schedule.source')}</span>
        <span className="livetv-source-title">{entry.sourceTitle ?? t('livetv.schedule.noSource')}</span>
        {!readOnly && (
          <button type="button" onClick={() => { setPicking(!picking); }} aria-expanded={picking}>
            {entry.sourceItemId === null && entry.sourcePlaylistId === null ? t('livetv.schedule.chooseSource') : t('livetv.schedule.changeSource')}
          </button>
        )}
        <ErrorLine message={sourceError} />
      </div>
      {picking && !readOnly && (
        <SourcePicker
          kind={entry.sourceKind}
          onPick={(id, title) => {
            onChange(withSource(entry, id, title));
            setPicking(false);
          }}
        />
      )}
      <FieldRow label={t('livetv.schedule.order')} error={at('order')}>
        {(props) => (
          <select {...props} disabled={readOnly} value={entry.order} onChange={(e) => { onChange(withOrder(entry, e.target.value as EntryForm['order'])); }}>
            {scheduleOrders.map((o) => (
              <option key={o} value={o}>
                {t(`livetv.schedule.orders.${o}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.schedule.playMode')} error={at('playMode')}>
        {(props) => (
          <select {...props} disabled={readOnly} value={entry.playMode} onChange={(e) => { onChange(withPlayMode(entry, e.target.value as EntryForm['playMode'])); }}>
            {schedulePlayModes.map((m) => (
              <option key={m} value={m}>
                {t(`livetv.schedule.playModes.${m}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      {entry.playMode === 'count' && (
        <FieldRow label={t('livetv.schedule.count')} error={at('count')}>
          {(props) => (
            <input {...props} type="number" disabled={readOnly} min={scheduleLimits.minCount} max={scheduleLimits.maxCount} value={entry.count} onChange={(e) => { onChange({ ...entry, count: e.target.value }); }} />
          )}
        </FieldRow>
      )}
      {entry.playMode === 'duration' && (
        <FieldRow label={t('livetv.schedule.durationMinutes')} error={at('durationMinutes')}>
          {(props) => (
            <input
              {...props}
              type="number"
              disabled={readOnly}
              min={scheduleLimits.minDuration}
              max={scheduleLimits.maxDuration}
              value={entry.durationMinutes}
              onChange={(e) => { onChange({ ...entry, durationMinutes: e.target.value }); }}
            />
          )}
        </FieldRow>
      )}
      {entry.order === 'random' && (
        <FieldRow label={t('livetv.schedule.minRepeatDistance')} error={at('minRepeatDistance')} hint={t('livetv.schedule.minRepeatDistanceHint')}>
          {(props) => (
            <input
              {...props}
              type="number"
              disabled={readOnly}
              min={scheduleLimits.minRepeat}
              max={scheduleLimits.maxRepeat}
              value={entry.minRepeatDistance}
              onChange={(e) => { onChange({ ...entry, minRepeatDistance: e.target.value }); }}
            />
          )}
        </FieldRow>
      )}
      <FieldRow label={t('livetv.schedule.fixedStart')} error={at('fixedStartLocal')} hint={t('livetv.schedule.timeZone', { zone: context.timeZone })}>
        {(props) => <input {...props} type="time" disabled={readOnly} value={entry.fixedStartLocal} onChange={(e) => { onChange({ ...entry, fixedStartLocal: e.target.value }); }} />}
      </FieldRow>
      <FieldRow label={t('livetv.schedule.customTitle')} error={at('customTitle')}>
        {(props) => <input {...props} disabled={readOnly} value={entry.customTitle} onChange={(e) => { onChange({ ...entry, customTitle: e.target.value }); }} />}
      </FieldRow>
      {(entry.sourceKind === 'season' || entry.sourceKind === 'show') && (
        <label className="choice">
          <input type="checkbox" disabled={readOnly} checked={entry.keepMultiPartTogether} onChange={(e) => { onChange({ ...entry, keepMultiPartTogether: e.target.checked }); }} />
          {t('livetv.schedule.keepMultiPart')}
        </label>
      )}
      <div className="actions">
        <button type="button" disabled={index === 0} onClick={() => { onMove(-1); }}>
          {t('livetv.schedule.entryUp')}
        </button>
        <button type="button" disabled={index === count - 1} onClick={() => { onMove(1); }}>
          {t('livetv.schedule.entryDown')}
        </button>
        <button type="button" className="danger" onClick={onRemove}>
          {t('livetv.schedule.removeEntry')}
        </button>
      </div>
    </fieldset>
  );
}

export function BlockEditor({
  block,
  index,
  count,
  onChange,
  onRemove,
  onMove,
  context,
}: {
  readonly block: BlockForm;
  readonly index: number;
  readonly count: number;
  readonly onChange: (block: BlockForm) => void;
  readonly onRemove: () => void;
  readonly onMove: (by: number) => void;
  readonly context: EditorContext;
}) {
  const { t } = useTranslation();
  const path = `blocks[${String(index)}]`;
  const at = (field: string) => context.messageAt(`${path}.${field}`);
  const legend = t('livetv.schedule.blockLegend', { n: index + 1 });
  const setEntries = (entries: EntryForm[]) => {
    onChange({ ...block, entries });
  };
  const toggleDay = (day: (typeof allDays)[number], on: boolean) => {
    const days = on ? allDays.filter((d) => d === day || block.days.includes(d)) : block.days.filter((d) => d !== day);
    onChange({ ...block, days });
  };
  return (
    <fieldset className="livetv-block" aria-label={legend}>
      <legend>{block.name.trim() === '' ? legend : `${legend}: ${block.name}`}</legend>
      <ErrorLine message={firstMessage(context, path, `${path}.id`)} />
      <FieldRow label={t('livetv.schedule.blockName')} error={at('name')}>
        {(props) => <input {...props} value={block.name} onChange={(e) => { onChange({ ...block, name: e.target.value }); }} />}
      </FieldRow>
      <fieldset className="livetv-days" aria-invalid={at('days') === null ? undefined : true}>
        <legend>{t('livetv.schedule.days')}</legend>
        {allDays.map((day) => (
          <label key={day} className="choice">
            <input type="checkbox" checked={block.days.includes(day)} onChange={(e) => { toggleDay(day, e.target.checked); }} />
            {t(`livetv.schedule.dayNames.${day}`)}
          </label>
        ))}
        <ErrorLine message={at('days')} />
      </fieldset>
      <FieldRow label={t('livetv.schedule.startLocal')} error={at('startLocal')} hint={t('livetv.schedule.timeZone', { zone: context.timeZone })}>
        {(props) => <input {...props} type="time" required value={block.startLocal} onChange={(e) => { onChange({ ...block, startLocal: e.target.value }); }} />}
      </FieldRow>
      <FillerSet
        scope={`${path}.fillers`}
        legend={t('livetv.schedule.blockFillers')}
        fillers={block.fillers}
        onChange={(fillers) => { onChange({ ...block, fillers }); }}
        context={context}
      />
      <ErrorLine message={at('entries')} />
      {block.entries.length === 0 && <p className="hint">{t('livetv.schedule.noEntries')}</p>}
      {block.entries.map((entry, e) => (
        <EntryEditor
          key={entry.key}
          entry={entry}
          path={`${path}.entries[${String(e)}]`}
          index={e}
          count={block.entries.length}
          context={context}
          onChange={(next) => { setEntries(block.entries.map((x, i) => (i === e ? next : x))); }}
          onRemove={() => { setEntries(block.entries.filter((_, i) => i !== e)); }}
          onMove={(by) => { setEntries(move(block.entries, e, by)); }}
        />
      ))}
      <div className="actions">
        <button type="button" disabled={block.entries.length >= scheduleLimits.maxEntriesPerBlock} onClick={() => { setEntries([...block.entries, newEntry()]); }}>
          {t('livetv.schedule.addEntry')}
        </button>
        <button type="button" disabled={index === 0} onClick={() => { onMove(-1); }}>
          {t('livetv.schedule.blockUp')}
        </button>
        <button type="button" disabled={index === count - 1} onClick={() => { onMove(1); }}>
          {t('livetv.schedule.blockDown')}
        </button>
        <button type="button" className="danger" onClick={onRemove}>
          {t('livetv.schedule.removeBlock')}
        </button>
      </div>
    </fieldset>
  );
}
