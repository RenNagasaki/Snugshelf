import { unwrap } from '../api/client';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { formatDay } from '../ui/format';
import { IconButton } from '../ui/IconButton';
import { itemKeys, type ItemDetail } from '../ui/items';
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
  return item === undefined ? null : <CleanupBannerFor item={item} />;
}

function CleanupBannerFor({ item }: { readonly item: ItemDetail }) {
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
 * Ohne eigene Markierung ein kleines Formular mit Ablauf und Notiz, sonst „Behalten bis … – nicht mehr behalten“ (Ablauf aus
 * `keptByMeUntil`, ohne Ablauf „Ohne Ende behalten – …“); Admins zusätzlich
 * Admin-Schutz. Danach Detail und eigene Liste neu (`CleanupBadge` rechnet der Server, N-6).
 */
export function KeepAction({ item }: ItemSlotProps) {
  return item === undefined ? null : <KeepActionFor item={item} />;
}

function KeepActionFor({ item }: { readonly item: ItemDetail }) {
  const { t, i18n } = useTranslation();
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
  const keptUntil = item.cleanup?.keptByMeUntil ?? null;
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
        <IconButton
          id={keepActionId}
          icon="keep"
          filled
          on
          label={keptUntil === null
            ? t('cleanup.keep.removeOpenEnded')
            : t('cleanup.keep.removeUntil', { date: formatDay(keptUntil, i18n.language) })}
          disabled={unkeep.isPending}
          onClick={() => { unkeep.mutate(false); }}
        />
      ) : (
        <IconButton
          id={keepActionId}
          icon="keep"
          aria-expanded={open}
          aria-controls={formId}
          label={t('cleanup.keep.open')}
          onClick={() => {
            keep.reset();
            setOpen(!open);
          }}
        />
      )}
      {admin &&
        (locked ? (
          <IconButton
            icon="shield"
            filled
            on
            label={t('cleanup.keep.unlock')}
            disabled={unkeep.isPending}
            onClick={() => { unkeep.mutate(true); }}
          />
        ) : (
          <IconButton
            icon="shield"
            label={t('cleanup.keep.lock')}
            disabled={keep.isPending}
            onClick={() => { keep.mutate({ locked: true }); }}
          />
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
            <IconButton icon="check" label={t('cleanup.keep.submit')} submit disabled={keep.isPending} />
            <IconButton icon="cross" label={t('admin.cleanup.cancel')} onClick={() => { setOpen(false); }} />
          </div>
        </form>
      )}
      <ErrorText error={error} />
      {errorCode(error) === 'keep.quota_exceeded' && <Link to="/keeps">{t('cleanup.keep.manage')}</Link>}
    </div>
  );
}
