import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import { EventTypes } from '../events/eventHub';
import { formatDate } from '../ui/format';
import { ErrorText } from '../ui/forms';
import { PageHeader } from '../ui/blocks';
import { IconButton } from '../ui/IconButton';

export function AdminNoticesPage() {
  const { t, i18n } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const [includeAcknowledged, setIncludeAcknowledged] = useState(false);
  const notices = useQuery({
    queryKey: ['notices', includeAcknowledged],
    queryFn: async () => unwrap(await api.GET('/api/v1/admin/notices', { params: { query: { includeAcknowledged } } })),
  });
  // Live über SSE (nur Admins sehen notice).
  useServerEvent(
    EventTypes.notice,
    useCallback(() => void queries.invalidateQueries({ queryKey: ['notices'] }), [queries]),
  );
  const ack = useMutation({
    mutationFn: async (id: string) => unwrap(await api.POST('/api/v1/admin/notices/{id}/ack', { params: { path: { id } } })),
    onSettled: () => queries.invalidateQueries({ queryKey: ['notices'] }),
  });
  // Text je Code (errors.<code>), die Meldung des Servers mit Zahlen und Namen bleibt als Detail darunter.
  const noticeText = (code: string, message: string) => t(`errors.${code}`, { defaultValue: message });
  return (
    <section>
      <PageHeader title={t('admin.notices.title')} />
      <label className="choice">
        <input type="checkbox" checked={includeAcknowledged} onChange={(e) => { setIncludeAcknowledged(e.target.checked); }} />
        {t('admin.notices.showAcknowledged')}
      </label>
      <ErrorText error={notices.error ?? ack.error} />
      {notices.data?.length === 0 && <p>{t('admin.notices.none')}</p>}
      <ul className="notices-list">
        {notices.data?.map((notice) => (
          <li key={notice.id} className={`severity-${notice.severity}`}>
            <p>
              <strong>{t(`admin.notices.severity.${notice.severity}`)}</strong> {noticeText(notice.code, notice.message)}
            </p>
            {i18n.exists(`errors.${notice.code}`) && <p className="hint">{notice.message}</p>}
            <p className="hint">
              {notice.code} · {t('admin.notices.count', { count: Number(notice.count) })} · {formatDate(notice.lastSeenAt, i18n.language)}
            </p>
            {notice.acknowledgedAt == null ? (
              <IconButton icon="check" label={t('admin.notices.ack')} onClick={() => { ack.mutate(notice.id); }} />
            ) : (
              <p className="hint">{t('admin.notices.acknowledged', { date: formatDate(notice.acknowledgedAt, i18n.language) })}</p>
            )}
          </li>
        ))}
      </ul>
    </section>
  );
}
