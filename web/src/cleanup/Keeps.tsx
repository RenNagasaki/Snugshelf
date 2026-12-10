import { unwrap } from '../api/client';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { formatDay } from '../ui/format';
import { IconButton } from '../ui/IconButton';
import { itemKeys } from '../ui/items';
import { useMe } from '../ui/me';
import { cleanupKeys } from './keys';
import { MoreButton, pageSize, useCursorList } from './paging';
import { countedKeeps, isExpired, toNumber, type KeepMarkView } from './model';
import { PageHeader } from '../ui/blocks';

/** Markierung entfernen (eigene, mit `locked` den Admin-Schutz), danach Listen und Detail neu. */
function useUnkeep() {
  const { api } = useServices();
  const client = useQueryClient();
  return useMutation({
    mutationFn: async ({ itemId, locked }: { itemId: string; locked: boolean }) => {
      unwrap(await api.DELETE('/api/v1/items/{id}/keep', { params: { path: { id: itemId }, query: locked ? { locked: true } : {} } }));
      return itemId;
    },
    onSuccess: (itemId) => {
      void client.invalidateQueries({ queryKey: ['cleanup', 'keeps'] });
      void client.invalidateQueries({ queryKey: cleanupKeys.candidatesPrefix });
      void client.invalidateQueries({ queryKey: itemKeys.detail(itemId) });
    },
  });
}

/**
 * `/admin/cleanup/keeps`: alle Markierungen ohne Notizen, Admin-Schutz aufheben, Cursor wie bei den Kandidaten. Fremde Markierungen ohne Schutz löscht der Admin nicht (D39/D105).
 */
export function AdminKeepsPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const { query: keeps, items } = useCursorList(cleanupKeys.keeps(), async (cursor, signal) =>
    unwrap(await api.GET('/api/v1/cleanup/keeps', { params: { query: { limit: pageSize, ...(cursor === null ? {} : { cursor }) } }, signal })),
  );
  const unkeep = useUnkeep();
  const [now] = useState(() => Date.now());
  return (
    <section aria-labelledby="cleanup-keeps-title">
      <PageHeader id="cleanup-keeps-title" title={t('admin.cleanup.keeps.title')} />
      <ErrorText error={keeps.error ?? unkeep.error} />
      {keeps.isSuccess && items.length === 0 && <p>{t('admin.cleanup.keeps.empty')}</p>}
      {items.length > 0 && (
        <table>
          <caption className="sr-only">{t('admin.cleanup.keeps.title')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.cleanup.candidates.item')}</th>
              <th scope="col">{t('admin.cleanup.keeps.user')}</th>
              <th scope="col">{t('admin.cleanup.keeps.locked')}</th>
              <th scope="col">{t('admin.cleanup.keeps.expires')}</th>
              <th scope="col">{t('admin.cleanup.candidates.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {items.map((keep) => (
              <tr key={keep.id}>
                <th scope="row">
                  <Link to="/item/$id" params={{ id: keep.itemId }}>
                    {keep.title ?? keep.itemId}
                  </Link>
                </th>
                <td>{keep.userName ?? '–'}</td>
                <td>{keep.locked ? t('admin.cleanup.keeps.yes') : t('admin.cleanup.keeps.no')}</td>
                <td>
                  {formatDay(keep.expiresAt, i18n.language)}
                  {isExpired(keep, now) && ` (${t('cleanup.keeps.expired')})`}
                </td>
                <td className="actions">
                  {keep.locked && (
                    <IconButton
                      icon="unlock"
                      tipAlign="end"
                      label={t('cleanup.keep.unlockOf', { title: keep.title ?? keep.itemId })}
                      disabled={unkeep.isPending}
                      onClick={() => { unkeep.mutate({ itemId: keep.itemId, locked: true }); }}
                    />
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <MoreButton query={keeps} />
    </section>
  );
}

/** `/keeps`: eigene Markierungen mit Notiz und Ablauf, Entfernen je Zeile, Kontingent („3 von 20“) bei `maxKeepMarks` > 0. */
export function KeepsPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const me = useMe();
  const keeps = useQuery({ queryKey: cleanupKeys.myKeeps, queryFn: async () => unwrap(await api.GET('/api/v1/users/me/keeps')) });
  const unkeep = useUnkeep();
  const [now] = useState(() => Date.now());
  const quota = toNumber(me.data?.maxKeepMarks);
  return (
    <section aria-labelledby="keeps-title">
      <PageHeader id="keeps-title" title={t('cleanup.keeps.title')} />
      <ErrorText error={keeps.error ?? unkeep.error} />
      {quota > 0 && keeps.data !== undefined && <p role="status">{t('cleanup.keeps.quota', { used: countedKeeps(keeps.data, now), max: quota })}</p>}
      {keeps.isSuccess && keeps.data.length === 0 && <p>{t('cleanup.keeps.empty')}</p>}
      <ul className="plain-list">
        {(keeps.data ?? []).map((keep) => (
          <li key={keep.id}>
            <KeepLine keep={keep} expired={isExpired(keep, now)} locale={i18n.language} />{' '}
            {!keep.locked && (
              <IconButton
                icon="cross"
                label={t('cleanup.keeps.removeOf', { title: keep.title ?? keep.itemId })}
                disabled={unkeep.isPending}
                onClick={() => { unkeep.mutate({ itemId: keep.itemId, locked: false }); }}
              />
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}

function KeepLine({ keep, expired, locale }: { readonly keep: KeepMarkView; readonly expired: boolean; readonly locale: string }) {
  const { t } = useTranslation();
  return (
    <>
      <Link to="/item/$id" params={{ id: keep.itemId }}>
        {keep.title ?? keep.itemId}
      </Link>
      {keep.locked && ` · ${t('cleanup.keeps.locked')}`}
      {keep.expiresAt != null && ` · ${t('cleanup.keeps.until', { date: formatDay(keep.expiresAt, locale) })}`}
      {expired && ` · ${t('cleanup.keeps.expired')}`}
      {keep.reason != null && keep.reason !== '' && ` · ${keep.reason}`}
    </>
  );
}
