import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import { PlaybackEventTypes } from '../player/sessionEvents';
import { formatTicks } from '../player/time';
import { ResourceCharts } from '../activity/ResourceCharts';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { formatDate, formatGigabytes } from '../ui/format';
import '../player/player.css';
import { PageHeader } from '../ui/blocks';

type ActivityView = components['schemas']['ActivityView'];
type TranscodingStatus = components['schemas']['TranscodingStatus'];

export const activityKey = ['activity'] as const;
const transcodingKey = ['system', 'transcoding'] as const;

/** Positionen laufen nur über `GET /activity` mit (das Event `session` trägt keine), Takt solange die Seite sichtbar ist. */
export const activityRefetchMs = 10_000;

/** Titel einer Zeile: bei Folgen „Serie · S01E02 · Folge“ (M3 Welle 0d, M-3). */
export function activityTitle(row: Pick<ActivityView, 'itemTitle' | 'showTitle' | 'seasonNumber' | 'episodeNumber'>): string {
  if (row.showTitle == null || row.showTitle === '') return row.itemTitle;
  const pad = (n: number | string | null | undefined) => (n == null ? '?' : String(n).padStart(2, '0'));
  const code = row.seasonNumber == null && row.episodeNumber == null ? null : `S${pad(row.seasonNumber)}E${pad(row.episodeNumber)}`;
  return [row.showTitle, code, row.itemTitle].filter((p) => p !== null && p !== '').join(' · ');
}

function TranscodingSummary({ status }: { readonly status: TranscodingStatus }) {
  const { t, i18n } = useTranslation();
  const test = status.selfTest;
  return (
    <div className="card">
      <h3>{t('admin.activity.transcoding.title')}</h3>
      <dl className="facts">
        <dt>{t('admin.activity.transcoding.hardware')}</dt>
        <dd>
          {status.hardware}
          {!status.hardwareAvailable && ` (${t('admin.activity.transcoding.unavailable')})`}
        </dd>
        <dt>{t('admin.activity.transcoding.encoders')}</dt>
        <dd>{status.videoEncoders.join(', ') || '–'}</dd>
        <dt>{t('admin.activity.transcoding.processes')}</dt>
        <dd>{String(status.processes)}</dd>
        <dt>{t('admin.activity.transcoding.space')}</dt>
        <dd>
          {status.maxSizeBytes == null
            ? formatGigabytes(status.usedBytes, i18n.language)
            : t('admin.activity.transcoding.spaceOf', { used: formatGigabytes(status.usedBytes, i18n.language), max: formatGigabytes(status.maxSizeBytes, i18n.language) })}
        </dd>
        <dt>{t('admin.activity.transcoding.selfTest')}</dt>
        <dd>
          {test == null
            ? t('admin.activity.transcoding.notTested')
            : t('admin.activity.transcoding.tested', {
                date: formatDate(test.testedAt, i18n.language),
                ok: test.encoders.filter((e) => e.ok).map((e) => e.encoder).join(', ') || '–',
              })}
        </dd>
      </dl>
    </div>
  );
}

/**
 * Admin-Dashboard `/admin` (Bereich `activity`, D118): oben die laufenden Wiedergaben (M3 Welle 2) aus `GET /activity` (User,
 * Device, Titel mit Serie und S/E, Modus mit Begründungen, Encoder, Position), neu geladen bei jedem Event `session` und
 * alle 10 s, solange die Seite sichtbar ist (`refetchInterval`, im Hintergrund pausiert). Stoppen per `DELETE /sessions/{id}`
 * (`EndReason=Stopped`, der Player zeigt „Wiedergabe wurde beendet“). Darunter Diagramme aus `GET /system/resources`
 * und der Stand von `GET /system/transcoding`.
 */
export function AdminDashboardPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const activity = useQuery({
    queryKey: activityKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/activity')),
    refetchInterval: activityRefetchMs,
  });
  const transcoding = useQuery({ queryKey: transcodingKey, queryFn: async () => unwrap(await api.GET('/api/v1/system/transcoding')) });
  useServerEvent(
    PlaybackEventTypes.session,
    useCallback(() => {
      void queries.invalidateQueries({ queryKey: activityKey });
    }, [queries]),
  );
  const stop = useMutation({
    mutationFn: async (sessionId: string) => {
      unwrap(await api.DELETE('/api/v1/sessions/{id}', { params: { path: { id: sessionId } } }));
    },
    onSettled: () => queries.invalidateQueries({ queryKey: activityKey }),
  });

  const rows = activity.data ?? [];
  return (
    <section aria-labelledby="dashboard-title">
      <PageHeader id="dashboard-title" title={t('admin.dashboard.title')} />
      <h3>{t('admin.activity.title')}</h3>
      <ErrorText error={activity.error ?? stop.error} />
      {activity.isSuccess && rows.length === 0 && <p role="status">{t('admin.activity.empty')}</p>}
      {rows.length > 0 && (
        <table className="activity-table">
          <caption>{t('admin.activity.caption', { count: rows.length })}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.activity.columns.user')}</th>
              <th scope="col">{t('admin.activity.columns.device')}</th>
              <th scope="col">{t('admin.activity.columns.title')}</th>
              <th scope="col">{t('admin.activity.columns.mode')}</th>
              <th scope="col">{t('admin.activity.columns.encoder')}</th>
              <th scope="col">{t('admin.activity.columns.position')}</th>
              <th scope="col">{t('admin.activity.columns.actions')}</th>
            </tr>
          </thead>
          <tbody>
            {rows.map((row) => {
              const title = activityTitle(row);
              return (
                <tr key={row.sessionId}>
                  <td>
                    {row.userName}
                    {row.isRemote && ` (${t('admin.activity.remote')})`}
                  </td>
                  <td>{row.deviceName}</td>
                  <th scope="row">{title}</th>
                  <td>
                    {t(`admin.activity.modes.${row.mode}`)}
                    {row.reasons.length > 0 && ` (${row.reasons.map((r) => t(`playback.reasons.${r}`, { defaultValue: r })).join(', ')})`}
                  </td>
                  <td>{row.encoder ?? '–'}</td>
                  <td>
                    {formatTicks(row.positionTicks)}
                    {row.paused && ` (${t('admin.activity.paused')})`}
                  </td>
                  <td className="actions">
                    <IconButton
                      icon="stop"
                      tipAlign="end"
                      label={t('admin.activity.stopFor', { user: row.userName, title })}
                      disabled={stop.isPending}
                      onClick={() => {
                        stop.mutate(row.sessionId);
                      }}
                    />
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
      <ResourceCharts />
      {transcoding.isSuccess && <TranscodingSummary status={transcoding.data} />}
      <ErrorText error={transcoding.error} />
    </section>
  );
}
