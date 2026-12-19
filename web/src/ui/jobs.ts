import type { components } from '../api/schema.gen';

/** Job, wie ihn `/jobs` und das SSE-Event `job` zeigen (D58, D65). */
export type JobView = components['schemas']['JobView'];
export type JobState = components['schemas']['JobState'];

export const jobStates: readonly JobState[] = ['queued', 'waitingForApproval', 'running', 'succeeded', 'failed', 'interrupted'];

/**
 * Was `POST /jobs` annimmt (`JobKinds.StartableByAdmin`, Beschreibung von `startJob` in der OpenAPI). Die API hat keine
 * Liste dazu, eine neue Art braucht hier eine Zeile und einen Text unter `jobs.kinds`.
 */
export const startableJobKinds = [
  'scan',
  'metadata-refresh',
  'trickplay',
  'housekeeping',
  'trash-purge',
  'stream-details',
  'backup',
  'db-maintenance',
  'rebuild-playcounts',
  'cleanup-import-orphans',
] as const;

/** Arten mit einer Bibliothek als Ziel (`JobKinds.PerLibrary`): `POST /jobs` nimmt `libraryId`, ohne gilt es für alle. */
export const perLibraryJobKinds: ReadonlySet<string> = new Set(['scan', 'metadata-refresh', 'trickplay']);

const finished: ReadonlySet<JobState> = new Set<JobState>(['succeeded', 'failed', 'interrupted']);

export function isFinished(state: JobState): boolean {
  return finished.has(state);
}

/** Rang für „welcher Stand ist neuer“: abgeschlossen > läuft > wartet. */
function rank(state: JobState): number {
  if (isFinished(state)) return 3;
  return state === 'running' ? 2 : 1;
}

/**
 * Neuerer von zwei Ständen desselben Jobs. Abruf und SSE können sich überholen (Abruf nach dem letzten Event), ein
 * späterer Zustand gewinnt, bei gleichem Rang der zweite (das Event).
 */
export function newerJob(a: JobView | null, b: JobView | null): JobView | null {
  if (a === null) return b;
  if (b === null) return a;
  return rank(a.state) > rank(b.state) ? a : b;
}

/** Daten eines SSE-Events `job` (JSON eines `JobView`), `null` bei unbrauchbarem Inhalt. */
export function parseJobEvent(data: string): JobView | null {
  try {
    const value: unknown = JSON.parse(data);
    if (typeof value !== 'object' || value === null) return null;
    const job = value as Partial<JobView>;
    if (typeof job.id !== 'string' || typeof job.kind !== 'string' || job.state === undefined || !jobStates.includes(job.state)) return null;
    return job as JobView;
  } catch {
    return null;
  }
}

/** Setzt einen Job in eine Liste (neueste zuerst): ersetzt nach id, sonst vorn. Mit Filter fällt ein anderer Zustand heraus. */
export function upsertJob(list: readonly JobView[], job: JobView, state?: JobState): JobView[] {
  const others = list.filter((j) => j.id !== job.id);
  if (state !== undefined && job.state !== state) return others;
  const index = list.findIndex((j) => j.id === job.id);
  if (index < 0) return [job, ...others];
  const result = [...list];
  result[index] = job;
  return result;
}

/** Fortschritt 0 bis 100 (gerundet) oder `null` ohne Angabe. `progress` kommt als Zahl oder Text (OpenAPI double). */
export function progressPercent(progress: JobView['progress']): number | null {
  if (progress === null) return null;
  const value = typeof progress === 'number' ? progress : Number(progress);
  if (!Number.isFinite(value)) return null;
  return Math.round(Math.min(1, Math.max(0, value)) * 100);
}

/** Zähler aus `Job.Result` (D65) sortiert nach Schlüssel. Werte kommen als Zahl oder Text (int64), formatiert in `locale`. */
export function resultEntries(result: JobView['result'], locale: string): [string, string][] {
  if (result === null) return [];
  const format = new Intl.NumberFormat(locale);
  return Object.entries(result)
    .sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))
    .map(([key, value]) => {
      const number = typeof value === 'number' ? value : Number(value);
      return [key, Number.isFinite(number) && String(number) === String(value) ? format.format(number) : String(value)];
    });
}
