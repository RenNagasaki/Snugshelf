import type { ArrCoverage, ArrLibraryCoverageView, LibraryView } from '../ui/libraries';
import type { ConditionVocabulary } from './conditions';
import vocabularyJson from './testVocabulary.json';
import type { CleanupCandidateView, CleanupRuleView, CleanupRunView, KeepMarkView, TrashEntryView } from './model';

/* Testdaten des Bereichs (nur Tests importieren diese Datei). */

/** Antwort von `GET /cleanup/rules/vocabulary`; `tests/backend-contract.test.ts` hält die Datei gleich mit der Backend-Fixture (`web/src/cleanup/CLAUDE.md`). */
export const vocabulary = vocabularyJson as ConditionVocabulary;

export function rule(over: Partial<CleanupRuleView> = {}): CleanupRuleView {
  return {
    id: 'rule-1',
    name: 'Old films',
    enabled: true,
    dryRun: true,
    dryRunReason: null,
    armedAt: null,
    userSet: 'automatic',
    excludeGuests: true,
    activePlaybackDays: 7,
    excludeContinuing: false,
    scope: 'movie',
    conditions: { group: 'and', children: [{ field: 'addedDaysAgo', op: '>', value: 90 }] },
    action: 'moveToTrash',
    graceDays: 7,
    schedule: null,
    maxItemsPerRun: null,
    maxBytesPerRun: null,
    libraryIds: ['lib-1'],
    users: [],
    createdAt: '2026-11-01T00:00:00Z',
    changedAt: '2026-11-01T00:00:00Z',
    version: 3,
    ...over,
  };
}

export function library(over: Partial<LibraryView> = {}): LibraryView {
  return {
    id: 'lib-1',
    name: 'Movies',
    type: 'movies',
    ratingCountry: 'US',
    scanSchedule: null,
    arrKind: null,
    historyBaselineAt: null,
    folders: [],
    deletingAt: null,
    deleteJobId: null,
    settings: {},
    typeAvailable: true,
    ...over,
  };
}

export const movies = library();
export const shows = library({ id: 'lib-2', name: 'Shows', type: 'shows' });
export const arrMovies = library({ id: 'lib-3', name: 'Radarr movies' });

/** Answer of `GET /integrations/arr/libraries`: Radarr and Radarr 4K cover `arrMovies` only. */
export const coverageList: ArrLibraryCoverageView[] = [
  { libraryId: 'lib-1', kind: 'radarr', instanceIds: [], complete: true },
  { libraryId: 'lib-2', kind: 'sonarr', instanceIds: [], complete: true },
  { libraryId: 'lib-3', kind: 'radarr', instanceIds: ['arr-1', 'arr-4k'], complete: true },
];

export const coverageOf = (list: readonly ArrLibraryCoverageView[]): ArrCoverage => new Map(list.map((c) => [c.libraryId, c]));

export function run(over: Partial<CleanupRunView> = {}): CleanupRunView {
  return {
    id: 'run-1',
    ruleId: 'rule-1',
    jobId: 'job-1',
    trigger: 'manual',
    dryRun: false,
    state: 'running',
    pausedReason: null,
    items: 0,
    bytes: 0,
    matched: 0,
    startedAt: '2026-11-20T10:00:00Z',
    finishedAt: null,
    ...over,
  };
}

export function candidate(over: Partial<CleanupCandidateView> = {}): CleanupCandidateView {
  return {
    id: 'cand-1',
    itemId: 'item-1',
    mediaVersionId: null,
    libraryId: 'lib-1',
    title: 'Alpha',
    state: 'pending',
    releasedReason: null,
    deleteAt: '2030-01-02T12:00:00Z',
    action: 'moveToTrash',
    step: 'none',
    bytes: 1_500_000_000,
    lastError: null,
    attempts: 0,
    runId: 'run-1',
    ruleIds: ['rule-1'],
    createdAt: '2026-11-20T10:00:00Z',
    changedAt: '2026-11-20T10:00:00Z',
    version: 1,
    ...over,
  };
}

export function keep(over: Partial<KeepMarkView> = {}): KeepMarkView {
  return {
    id: 'keep-1',
    itemId: 'item-1',
    title: 'Alpha',
    userId: 'u1',
    userName: 'anna',
    locked: false,
    reason: null,
    expiresAt: null,
    createdAt: '2026-11-20T10:00:00Z',
    ...over,
  };
}

export function trashEntry(over: Partial<TrashEntryView> = {}): TrashEntryView {
  return {
    id: 'trash-1',
    libraryFolderId: 'folder-1',
    itemId: 'item-1',
    mediaFileId: 'file-1',
    title: 'Alpha',
    originalPath: '/media/movies/Alpha/Alpha.mkv',
    trashPath: '/media/movies/.snugshelf-trash/2026-11-20/x/Alpha.mkv',
    size: 2_000_000_000,
    deletedAt: '2026-11-20T10:00:00Z',
    restoredAt: null,
    purgedAt: null,
    ...over,
  };
}
