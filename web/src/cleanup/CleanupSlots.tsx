import { unwrap } from '../api/client';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { formatDay } from '../ui/format';
import { Icon, iconLabel, iconPaths } from '../ui/icons';
import { itemKeys } from '../ui/items';
import { cleanupKeys } from './keys';
import { endOfLocalDay, errorCode, localToday, type KeepRequest } from './model';
import './cleanup.css';

/** Id des Behalten-Knopfs, Ziel des Links im Banner. */
export const keepActionId = 'cleanup-keep';

/**
 * Slot `banner` der Detailseite (M4 Welle 0c): „wird am … gelöscht“ aus `item.cleanup` (`CleanupBadge`), dazu ob der
 * User das Item behält oder ein Admin-Schutz besteht, sonst ein Link zum Behalten-Schalter. Regelnamen nur für Admins
 * (der Server liefert sie nur dann).
 */
export function CleanupBanner({ item }: ItemSlotProps) {
  const { t, i18n } = useTranslation();
  const badge = item.cleanup;
  if (badge == null || badge.deleteAt == null) return null;
  const rules = badge.ruleNames ?? [];
  return (
    <div className="cleanup-banner">
      <p role="status">
        {t('cleanup.banner.deleteAt', { date: formatDay(badge.deleteAt, i18n.language) })}
        {badge.keptByMe && ` ${t('cleanup.banner.keptByMe')}`}
        {badge.locked && ` ${t('cleanup.banner.locked')}`}
        {rules.length > 0 && ` ${t('cleanup.banner.rules', { rules: rules.join(', ') })}`}
      </p>
      {!badge.keptByMe && !badge.locked && <a href={`#${keepActionId}`}>{t('cleanup.banner.keepLink')}</a>}
    </div>
  );
}

/**
 * Slot `actions` (order 30): Behalten-Schalter für jeden User, der das Item sieht (`POST/DELETE /items/{id}/keep`).
 * Ohne eigene Markierung ein kleines Formular mit Ablauf und Notiz, sonst „Nicht mehr behalten“; Admins zusätzlich
 * Admin-Schutz. Danach Detail und eigene Liste neu (`CleanupBadge` rechnet der Server, N-6).
 */
export function KeepAction({ item }: ItemSlotProps) {
  const { t } = useTranslation();
  const { api } = useServices();
  const auth = useAuth();
  const client = useQueryClient();
  const [open, setOpen] = useState(false);
  const [until, setUntil] = useState('');
  const [note, setNote] = useState('');
  const untilId = useId();
  const noteId = useId();
  const formId = useId();
  const kept = item.cleanup?.keptByMe === true;
  const locked = item.cleanup?.locked === true;
  const admin = auth.status === 'signedIn' && auth.role === 'admin';
  const refresh = () => {
    void client.invalidateQueries({ queryKey: itemKeys.detail(item.id) });
    void client.invalidateQueries({ queryKey: cleanupKeys.myKeeps });
  };
  const keep = useMutation({
    mutationFn: async (body: KeepRequest) => unwrap(await api.POST('/api/v1/items/{id}/keep', { params: { path: { id: item.id } }, body })),
    onSuccess: () => {
      setOpen(false);
      setUntil('');
      setNote('');
      refresh();
    },
  });
  const unkeep = useMutation({
    mutationFn: async (lock: boolean) => {
      unwrap(await api.DELETE('/api/v1/items/{id}/keep', { params: { path: { id: item.id }, query: lock ? { locked: true } : {} } }));
    },
    onSuccess: refresh,
  });
  if (auth.status !== 'signedIn') return null;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    const body: KeepRequest = {};
    const expiresAt = until === '' ? null : endOfLocalDay(until);
    if (expiresAt !== null) body.expiresAt = expiresAt;
    if (note.trim() !== '') body.reason = note.trim();
    keep.mutate(body);
  };
  const error = keep.error ?? unkeep.error;
  return (
    <div className="cleanup-keep">
      {kept ? (
        <button
          id={keepActionId}
          type="button"
          className="icon-button is-on"
          {...iconLabel(t('cleanup.keep.remove'))}
          disabled={unkeep.isPending}
          onClick={() => { unkeep.mutate(false); }}
        >
          <Icon d={iconPaths.keep} filled />
        </button>
      ) : (
        <button
          id={keepActionId}
          type="button"
          aria-expanded={open}
          aria-controls={formId}
          className="icon-button"
          {...iconLabel(t('cleanup.keep.open'))}
          onClick={() => {
            keep.reset();
            setOpen(!open);
          }}
        >
          <Icon d={iconPaths.keep} />
        </button>
      )}
      {admin &&
        (locked ? (
          <button
            type="button"
            className="icon-button is-on"
            {...iconLabel(t('cleanup.keep.unlock'))}
            disabled={unkeep.isPending}
            onClick={() => { unkeep.mutate(true); }}
          >
            <Icon d={iconPaths.shield} filled />
          </button>
        ) : (
          <button
            type="button"
            className="icon-button"
            {...iconLabel(t('cleanup.keep.lock'))}
            disabled={keep.isPending}
            onClick={() => { keep.mutate({ locked: true }); }}
          >
            <Icon d={iconPaths.shield} />
          </button>
        ))}
      {open && !kept && (
        <form id={formId} className="card" onSubmit={submit} aria-label={t('cleanup.keep.form')}>
          <div className="field">
            <label htmlFor={untilId}>{t('cleanup.keep.until')}</label>
            <input id={untilId} type="date" min={localToday(new Date())} value={until} onChange={(e) => { setUntil(e.target.value); }} />
            <p className="hint">{t('cleanup.keep.untilHint')}</p>
          </div>
          <div className="field">
            <label htmlFor={noteId}>{t('cleanup.keep.note')}</label>
            <textarea id={noteId} maxLength={500} value={note} onChange={(e) => { setNote(e.target.value); }} />
          </div>
          <div className="actions">
            <button type="submit" disabled={keep.isPending}>
              {t('cleanup.keep.submit')}
            </button>
            <button type="button" onClick={() => { setOpen(false); }}>
              {t('admin.cleanup.cancel')}
            </button>
          </div>
        </form>
      )}
      <ErrorText error={error} />
      {errorCode(error) === 'keep.quota_exceeded' && <Link to="/keeps">{t('cleanup.keep.manage')}</Link>}
    </div>
  );
}
