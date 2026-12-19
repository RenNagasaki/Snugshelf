import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { LineChart } from '../ui/charts';
import { ErrorText } from '../ui/forms';
import { formatBitRate, formatBytes, formatPercent, niceMax } from '../ui/format';

type ResourceUsageView = components['schemas']['ResourceUsageView'];
type ResourceSample = components['schemas']['ResourceSample'];

export const resourcesKey = ['system', 'resources'] as const;

/** So oft fragt das Dashboard nach, solange die Seite sichtbar ist (Takt des Servers, D118). */
export const resourcesRefetchMs = 2_000;

/** Zehn Minuten bei 2 s, wie `ResourceMonitor.Capacity`. */
export const resourceCapacity = 300;

const num = (v: number | string | null | undefined) => (v == null ? null : Number(v));

/** Werte einer Spalte aller Messungen. */
function column(samples: readonly ResourceSample[], pick: (s: ResourceSample) => number | string | null | undefined): (number | null)[] {
  return samples.map((s) => num(pick(s)));
}

const highest = (values: readonly (number | null)[]) => values.reduce<number>((m, v) => (v != null && v > m ? v : m), 0);

/** Tabelle aller Messungen, neueste zuerst (Ersatz für die Diagramme, nur aufgeklappt gerendert). */
function SampleTable({ samples }: { readonly samples: readonly ResourceSample[] }) {
  const { t, i18n } = useTranslation();
  const locale = i18n.language;
  const shown = (v: number | null, format: (v: number) => string) => (v == null ? '–' : format(v));
  return (
    <table className="resource-table">
      <caption>{t('admin.dashboard.table.caption')}</caption>
      <thead>
        <tr>
          <th scope="col">{t('admin.dashboard.table.time')}</th>
          <th scope="col">{t('admin.dashboard.cpu.title')}</th>
          <th scope="col">{t('admin.dashboard.memory.title')}</th>
          <th scope="col">{t('admin.dashboard.bandwidth.local')}</th>
          <th scope="col">{t('admin.dashboard.bandwidth.remote')}</th>
          <th scope="col">{t('admin.dashboard.gpu.usage')}</th>
          <th scope="col">{t('admin.dashboard.gpu.encoder')}</th>
          <th scope="col">{t('admin.dashboard.gpu.decoder')}</th>
        </tr>
      </thead>
      <tbody>
        {[...samples].reverse().map((s) => (
          <tr key={s.at}>
            <th scope="row">{new Date(s.at).toLocaleTimeString(locale)}</th>
            <td>{formatPercent(s.cpuPercent, locale)}</td>
            <td>{formatBytes(s.memoryBytes, locale)}</td>
            <td>{formatBitRate(s.sentLocalBytesPerSecond, locale)}</td>
            <td>{formatBitRate(s.sentRemoteBytesPerSecond, locale)}</td>
            <td>{shown(num(s.gpuPercent), (v) => formatPercent(v, locale))}</td>
            <td>{shown(num(s.gpuEncoderPercent), (v) => formatPercent(v, locale))}</td>
            <td>{shown(num(s.gpuDecoderPercent), (v) => formatPercent(v, locale))}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}

/** Die vier Diagramme aus einem Stand von `GET /system/resources`. */
export function ResourceChartsView({ usage }: { readonly usage: ResourceUsageView }) {
  const { t, i18n } = useTranslation();
  const [table, setTable] = useState(false);
  const locale = i18n.language;
  const samples = usage.samples;
  const times = samples.map((s) => s.at);
  const interval = Number(usage.intervalSeconds);
  const common = { times, capacity: resourceCapacity, intervalSeconds: interval };

  const cpu = column(samples, (s) => s.cpuPercent);
  const memory = column(samples, (s) => s.memoryBytes);
  const local = column(samples, (s) => s.sentLocalBytesPerSecond);
  const remote = column(samples, (s) => s.sentRemoteBytesPerSecond);
  const memoryLimit = Number(usage.memoryLimitBytes);
  const percent = (v: number) => formatPercent(v, locale);
  const bytes = (v: number) => formatBytes(v, locale);
  const bitRate = (v: number) => formatBitRate(v, locale);

  return (
    <section aria-labelledby="resources-title">
      <h3 id="resources-title" className="sr-only">
        {t('admin.dashboard.resources')}
      </h3>
      <div className="chart-grid-cards">
        <LineChart
          {...common}
          title={t('admin.dashboard.bandwidth.title')}
          subtitle={t('admin.dashboard.bandwidth.subtitle')}
          series={[
            { key: 'local', label: t('admin.dashboard.bandwidth.local'), values: local, tone: 1 },
            { key: 'remote', label: t('admin.dashboard.bandwidth.remote'), values: remote, tone: 2 },
          ]}
          max={niceMax(Math.max(highest(local), highest(remote)) * 1.2, 125_000)}
          format={bitRate}
        />
        <LineChart
          {...common}
          title={t('admin.dashboard.cpu.title')}
          subtitle={t('admin.dashboard.cpu.subtitle', { count: Number(usage.cpuCores) })}
          series={[{ key: 'cpu', label: t('admin.dashboard.cpu.series'), values: cpu, tone: 1 }]}
          max={100}
          format={percent}
        />
        <LineChart
          {...common}
          title={t('admin.dashboard.memory.title')}
          subtitle={t('admin.dashboard.memory.subtitle', { limit: bytes(memoryLimit) })}
          series={[{ key: 'memory', label: t('admin.dashboard.memory.series'), values: memory, tone: 1 }]}
          max={Math.min(niceMax(highest(memory) * 1.2, 100_000_000), Math.max(memoryLimit, 1))}
          format={bytes}
        />
        {usage.gpu == null ? (
          <div className="card chart">
            <h3>{t('admin.dashboard.gpu.title')}</h3>
            <p className="chart-empty">{t(`admin.dashboard.gpu.reasons.${usage.gpuUnavailable ?? 'unavailable'}`, { defaultValue: usage.gpuUnavailable ?? '' })}</p>
          </div>
        ) : (
          <LineChart
            {...common}
            title={t('admin.dashboard.gpu.title')}
            subtitle={t('admin.dashboard.gpu.subtitle', { name: usage.gpu.name, memory: bytes(Number(usage.gpu.memoryTotalBytes)) })}
            series={[
              { key: 'gpu', label: t('admin.dashboard.gpu.usage'), values: column(samples, (s) => s.gpuPercent), tone: 1 },
              { key: 'encoder', label: t('admin.dashboard.gpu.encoder'), values: column(samples, (s) => s.gpuEncoderPercent), tone: 2 },
              { key: 'decoder', label: t('admin.dashboard.gpu.decoder'), values: column(samples, (s) => s.gpuDecoderPercent), tone: 3 },
            ]}
            max={100}
            format={percent}
          />
        )}
      </div>
      {samples.length > 0 && (
        <details
          className="resource-details"
          onToggle={(event) => {
            setTable(event.currentTarget.open);
          }}
        >
          <summary>{t('admin.dashboard.table.show')}</summary>
          {table && <SampleTable samples={samples} />}
        </details>
      )}
    </section>
  );
}

/** Lädt `GET /system/resources` im Takt des Servers, im Hintergrund pausiert (React Query). */
export function ResourceCharts() {
  const { api } = useServices();
  const usage = useQuery({
    queryKey: resourcesKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/system/resources')),
    refetchInterval: resourcesRefetchMs,
  });
  return (
    <>
      <ErrorText error={usage.error} />
      {usage.isSuccess && <ResourceChartsView usage={usage.data} />}
    </>
  );
}
