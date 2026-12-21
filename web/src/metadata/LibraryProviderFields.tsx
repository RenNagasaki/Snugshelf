import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Tag } from '../ui/blocks';
import { IconButton } from '../ui/IconButton';
import type { LibraryTypeView } from '../ui/libraries';
import { moveBy } from '../ui/sidebar/order';
import { defaultOrdering, effectiveProviders, fileOrdering, orderingOptions, servingProviders, type MetadataProviderView } from './providers';
import './metadata.css';

type Direction = 'up' | 'down';

interface Row {
  readonly id: string;
  readonly label: string;
  readonly listed: boolean;
  readonly active: boolean;
  /** A stored id no registered provider of the type answers to. */
  readonly missing: boolean;
}

/** Listed ids first (stored ids without a provider only while the list is stored), then the other serving providers. */
function providerRows(value: readonly string[] | null, type: LibraryTypeView | undefined, providers: readonly MetadataProviderView[]): Row[] {
  const serving = servingProviders(providers, type);
  const byId = new Map(serving.map((p) => [p.id, p]));
  const listed = value ?? effectiveProviders(null, type, providers).map((p) => p.id);
  const rows = listed.flatMap((id): Row[] => {
    const provider = byId.get(id);
    if (provider !== undefined) return [{ id, label: provider.label, listed: true, active: provider.active, missing: false }];
    return value === null ? [] : [{ id, label: id, listed: true, active: false, missing: true }];
  });
  const shown = new Set(listed);
  return [...rows, ...serving.filter((p) => !shown.has(p.id)).map((p) => ({ id: p.id, label: p.label, listed: false, active: p.active, missing: false }))];
}

/**
 * The ordered metadata provider list of a library (decision 4): a tick takes a provider into the list, the move buttons
 * order the ticked ones. `value` `null` is the type's default (setting absent), "Reset to default" returns to it. A change
 * drops stored ids without a provider, the API refuses a changed list that names one.
 */
export function ProviderListField({
  value,
  type,
  providers,
  onChange,
}: {
  readonly value: readonly string[] | null;
  readonly type: LibraryTypeView | undefined;
  readonly providers: readonly MetadataProviderView[];
  readonly onChange: (next: readonly string[] | null) => void;
}) {
  const { t } = useTranslation();
  const hintId = useId();
  const list = useRef<HTMLOListElement>(null);
  const [moved, setMoved] = useState<{ readonly id: string; readonly direction: Direction } | null>(null);
  const [announcement, setAnnouncement] = useState('');
  const rows = providerRows(value, type, providers);
  const listed = rows.filter((r) => r.listed);
  useEffect(() => {
    if (moved === null) return;
    // The moved row's button keeps the focus; at either end the other one takes it, as a disabled button cannot.
    const row = list.current?.querySelector(`[data-provider="${CSS.escape(moved.id)}"]`);
    const same = row?.querySelector<HTMLButtonElement>(`[data-control="${moved.direction}"]`);
    const other = row?.querySelector<HTMLButtonElement>(`[data-control="${moved.direction === 'up' ? 'down' : 'up'}"]`);
    (same?.disabled === false ? same : other)?.focus();
  }, [moved]);
  if (rows.length === 0) return null;
  const known = new Set(rows.filter((r) => !r.missing).map((r) => r.id));
  const change = (next: readonly string[]) => {
    onChange(next.filter((id) => known.has(id)));
  };
  const ids = listed.map((r) => r.id);
  const move = (row: Row, direction: Direction) => {
    const next = moveBy(ids, row.id, direction === 'up' ? -1 : 1);
    change(next);
    setAnnouncement(t('admin.libraries.providers.position', { label: row.label, position: next.indexOf(row.id) + 1, count: next.length }));
    setMoved({ id: row.id, direction });
  };
  return (
    <fieldset className="provider-list" aria-describedby={hintId}>
      <legend>{t('admin.libraries.providers.legend')}</legend>
      <p className="hint" id={hintId}>
        {t('admin.libraries.providers.hint')}
      </p>
      <ol ref={list} aria-label={t('admin.libraries.providers.listLabel')}>
        {rows.map((row) => {
          const index = ids.indexOf(row.id);
          return (
            <li key={row.id} data-provider={row.id}>
              <label className="choice">
                <input
                  type="checkbox"
                  checked={row.listed}
                  onChange={(e) => {
                    change(e.target.checked ? [...ids, row.id] : ids.filter((id) => id !== row.id));
                  }}
                />
                {row.label}
              </label>
              {row.missing ? (
                <Tag tone="warn" title={t('admin.libraries.providers.missingHint')}>
                  {t('admin.libraries.providers.missing')}
                </Tag>
              ) : (
                !row.active && (
                  <Tag tone="warn" title={t('admin.libraries.providers.inactiveHint')}>
                    {t('admin.libraries.providers.inactive')}
                  </Tag>
                )
              )}
              {row.listed && (
                <span className="provider-move">
                  <IconButton
                    icon="up"
                    size={16}
                    data-control="up"
                    label={t('admin.libraries.providers.moveUp', { label: row.label })}
                    tipAlign="end"
                    disabled={index === 0}
                    onClick={() => {
                      move(row, 'up');
                    }}
                  />
                  <IconButton
                    icon="down"
                    size={16}
                    data-control="down"
                    label={t('admin.libraries.providers.moveDown', { label: row.label })}
                    tipAlign="end"
                    disabled={index === ids.length - 1}
                    onClick={() => {
                      move(row, 'down');
                    }}
                  />
                </span>
              )}
            </li>
          );
        })}
      </ol>
      {value === null ? (
        <p className="hint">{t('admin.libraries.providers.isDefault')}</p>
      ) : (
        <button
          type="button"
          className="link"
          onClick={() => {
            onChange(null);
            setAnnouncement(t('admin.libraries.providers.resetDone'));
          }}
        >
          {t('admin.libraries.providers.reset')}
        </button>
      )}
      <p className="sr-only" role="status">
        {announcement}
      </p>
    </fieldset>
  );
}

/**
 * The library's episode ordering (decision 8): `file` and the orderings of the providers in the list being edited; the
 * empty value is the default the server computes from that list. Orderings of inactive providers stay visible but cannot
 * be chosen, a stored value no provider reports any more stays, marked.
 */
export function EpisodeOrderingField({
  value,
  providerIds,
  type,
  providers,
  onChange,
}: {
  readonly value: string;
  readonly providerIds: readonly string[] | null;
  readonly type: LibraryTypeView | undefined;
  readonly providers: readonly MetadataProviderView[] | undefined;
  readonly onChange: (next: string) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const effective = effectiveProviders(providerIds, type, providers ?? []);
  const fileLabel = t('admin.libraries.orderings.file');
  const fallback = defaultOrdering(effective);
  const defaultLabel =
    providers === undefined
      ? t('admin.libraries.orderingDefaultPlain')
      : t('admin.libraries.orderingDefault', { ordering: fallback.value === fileOrdering ? fileLabel : (fallback.label ?? fallback.value) });
  return (
    <div className="field">
      <label htmlFor={id}>{t('admin.libraries.episodeOrdering')}</label>
      <select
        id={id}
        value={value}
        onChange={(e) => {
          onChange(e.target.value);
        }}
      >
        <option value="">{defaultLabel}</option>
        {orderingOptions(effective, value).map((o) => {
          const label = o.value === fileOrdering ? fileLabel : (o.label ?? o.value);
          return (
            <option key={o.value} value={o.value} disabled={o.inactive && o.value !== value}>
              {o.unavailable
                ? t('admin.libraries.orderingUnavailable', { label })
                : o.inactive
                  ? t('admin.libraries.orderingInactive', { label })
                  : label}
            </option>
          );
        })}
      </select>
    </div>
  );
}
