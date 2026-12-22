import type { ImportRunReport, ImportRunView, ImportSourceView } from './model';

/** Testdaten der Import-Tests (nur Tests importieren diese Datei). */
export const source: ImportSourceView = {
  id: 'src-1',
  type: 'plex',
  name: 'Plex',
  sourceInstanceKey: 'abc',
  platform: 'posix',
  url: 'http://plex:32400',
  hasToken: true,
  pathMappings: [{ from: '/data/movies', to: '/media/movies' }],
  libraries: [{ sourceLibraryKey: '1', libraryId: 'lib-1' }],
  schedule: '0 3 * * *',
  parallelMode: false,
  maxImportAgeHours: 6,
  lastRunAt: null,
  lastSuccessAt: null,
  archivedAt: null,
  createdAt: '2026-11-24T10:00:00Z',
  typeAvailable: true,
};

export const report: ImportRunReport = {
  users: [],
  libraries: [],
  accountsWithReadGaps: ['acc-2'],
  baselineSet: false,
  baselineNeedsConfirmation: true,
  sourceResetSuspected: false,
  playsWithoutSourceItem: 0,
  missingSourceItems: 0,
  accountsUnavailable: [],
  unmatchedItems: [],
  unmatchedItemsTruncated: false,
  accountNames: {},
};

export function run(id: string, patch: Partial<ImportRunView> = {}): ImportRunView {
  return {
    id,
    importSourceId: 'src-1',
    jobId: `job-${id}`,
    trigger: 'manual',
    dryRun: false,
    status: 'succeeded',
    startedAt: '2026-11-24T10:00:00Z',
    finishedAt: '2026-11-24T10:05:00Z',
    report: null,
    ...patch,
  };
}
