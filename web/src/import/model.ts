import type { components } from '../api/schema.gen';
import { EventTypes } from '../events/eventHub';

/** DTOs der Import-API (`src/Snugshelf.Import/ImportViews.cs`, M3.5). */
export type ImportSourceView = components['schemas']['ImportSourceView'];
export type ImportSourceCreate = components['schemas']['ImportSourceCreate'];
export type ImportSourceUpdate = components['schemas']['ImportSourceUpdate'];
export type ImportSourceTestView = components['schemas']['ImportSourceTestView'];
export type SourceLibraryView = components['schemas']['SourceLibraryView'];
export type ImportSourceLibraryView = components['schemas']['ImportSourceLibraryView'];
export type PathMapping = components['schemas']['PathMapping'];
export type ImportAccountView = components['schemas']['ImportAccountView'];
export type ImportAccountAssignment = components['schemas']['ImportAccountAssignment'];
export type SourceAccountAccess = components['schemas']['SourceAccountAccess'];
export type ImportRunView = components['schemas']['ImportRunView'];
export type ImportRunReport = components['schemas']['ImportRunReport'];
export type ImportRunUnmatchedItem = components['schemas']['ImportRunUnmatchedItem'];
export type SelfImportPart = components['schemas']['SelfImportPart'];
export type SelfImportServerView = components['schemas']['SelfImportServerView'];

/** Parts of a self-import in display order (`SelfImportPart`, D155 (h)); texts under `selfImport.partNames.*`. */
export const selfImportParts = ['watchlist', 'playlists', 'watched', 'ratings'] as const satisfies readonly SelfImportPart[];

/** Counters of a self-import job (`ImportRunJob.SelfResultKeys`); texts under `selfImport.result.*`. */
export const selfImportResultKeys = [
  'self.watchlist-on-shelf',
  'self.watchlist-wishes',
  'self.watchlist-unchanged',
  'self.watchlist-skipped',
  'self.watchlist-private',
  'self.playlists',
  'self.playlist-entries',
  'self.playlist-unmatched',
  'self.imported',
  'self.unchanged',
  'self.unmatched',
] as const;

/**
 * Types the create form can offer, each only while `listImportSourceTypes` has it. A fixed list: a new type needs a
 * line here and a text under `admin.import.types`.
 */
export const sourceTypes = ['plex'] as const;
export type SourceType = (typeof sourceTypes)[number];

/**
 * Gründe in `ImportRunUnmatchedItem.Reason` (`ImportViews.cs`). Die API hat keine Liste dazu, ein unbekannter Grund
 * erscheint roh.
 */
export const unmatchedReasons = ['noMatch', 'multiple', 'orderingMismatch'] as const;

/** Grenze für die Quote der Ungematchten je Bibliothek (Ausstiegskriterium M3.5: unter 2 %). */
export const unmatchedRatioLimit = 0.02;

/** Client-Event `import-progress` (`ImportProgressEvent` in Core, steht nicht in OpenAPI). */
export const importProgressEvent = EventTypes.importProgress;

/** Phasen von `ImportProgressEvent.Phase` (Server `ImportProgressPhases`, D98), Texte unter `admin.import.phases.*`. */
export const importPhases = ['waiting', 'read', 'match', 'write', 'done', 'failed'] as const;

export interface ImportProgress {
  readonly jobId: string;
  /** `null` beim Neuabgleich (nur Job). */
  readonly runId: string | null;
  readonly importSourceId: string | null;
  readonly phase: string;
  /** 0 bis 1. */
  readonly progress: number;
  readonly counters: Readonly<Record<string, number>>;
}

/** Daten eines Events `import-progress`, `null` bei unbrauchbarem Inhalt. */
export function parseImportProgress(data: string): ImportProgress | null {
  try {
    const value: unknown = JSON.parse(data);
    if (typeof value !== 'object' || value === null) return null;
    const raw = value as Record<string, unknown>;
    if (typeof raw.jobId !== 'string' || typeof raw.phase !== 'string') return null;
    const progress = typeof raw.progress === 'number' ? raw.progress : Number(raw.progress);
    const counters: Record<string, number> = {};
    if (typeof raw.counters === 'object' && raw.counters !== null) {
      for (const [name, count] of Object.entries(raw.counters as Record<string, unknown>)) {
        const number = typeof count === 'number' ? count : Number(count);
        if (Number.isFinite(number)) counters[name] = number;
      }
    }
    return {
      jobId: raw.jobId,
      runId: typeof raw.runId === 'string' ? raw.runId : null,
      importSourceId: typeof raw.importSourceId === 'string' ? raw.importSourceId : null,
      phase: raw.phase,
      progress: Number.isFinite(progress) ? Math.min(1, Math.max(0, progress)) : 0,
      counters,
    };
  } catch {
    return null;
  }
}

/** Query-Schlüssel des Bereichs, alle unter `['import', …]`. */
export const importKeys = {
  all: ['import'] as const,
  sources: ['import', 'sources'] as const,
  sourceTypes: ['import', 'source-types'] as const,
  test: (id: string) => ['import', 'sources', id, 'test'] as const,
  accounts: (id: string) => ['import', 'sources', id, 'accounts'] as const,
  runs: (sourceId: string) => ['import', 'runs', sourceId] as const,
  run: (id: string) => ['import', 'run', id] as const,
  /** Quell-Items einer Quelle je Filter (`GET …/items`, Seiten per Cursor). */
  items: (sourceId: string, status: string, matchedBy: string) => ['import', 'items', sourceId, status, matchedBy] as const,
  /** Suche nach einem Ziel-Item für die Zuordnung (`GET /search`). */
  itemSearch: (term: string) => ['import', 'item-search', term] as const,
};

/** Zahl aus einem int64/double der OpenAPI (Zahl oder Text). */
export function num(value: number | string): number {
  return typeof value === 'number' ? value : Number(value);
}

/** Quote 0 bis 1 als Prozent mit einer Nachkommastelle. */
export function formatRatio(ratio: number | string, locale: string): string {
  return new Intl.NumberFormat(locale, { style: 'percent', minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(num(ratio));
}

/** Zeile des Pfad-Mappings im Formular. */
export interface MappingDraft {
  readonly from: string;
  readonly to: string;
}

/** Leere Zeilen fallen weg, Ränder werden abgeschnitten. */
export function toPathMappings(rows: readonly MappingDraft[]): PathMapping[] {
  return rows.map((r) => ({ from: r.from.trim(), to: r.to.trim() })).filter((r) => r.from !== '' || r.to !== '');
}

/** Zuordnung Quell-Bibliothek → Snugshelf-Bibliothek, `''` = nicht importieren. */
export type LibraryChoice = Readonly<Record<string, string>>;

export function libraryChoices(mapped: readonly ImportSourceLibraryView[]): LibraryChoice {
  return Object.fromEntries(mapped.map((m) => [m.sourceLibraryKey, m.libraryId]));
}

export function toLibraryMappings(choice: LibraryChoice): ImportSourceLibraryView[] {
  return Object.entries(choice)
    .filter(([, libraryId]) => libraryId !== '')
    .map(([sourceLibraryKey, libraryId]) => ({ sourceLibraryKey, libraryId }));
}

/** Formularstand einer Quelle (Bearbeiten nach dem Anlegen, R-M8). Leere Texte heißen „nicht gesetzt“. */
export interface SourceDraft {
  readonly name: string;
  readonly url: string;
  /** Leer = unverändert (das gespeicherte Token kommt nie zurück). */
  readonly token: string;
  readonly mappings: readonly MappingDraft[];
  readonly libraries: LibraryChoice;
  readonly schedule: string;
  readonly parallelMode: boolean;
  readonly maxImportAgeHours: string;
}

export function draftFromSource(source: ImportSourceView): SourceDraft {
  return {
    name: source.name,
    url: source.url ?? '',
    token: '',
    mappings: source.pathMappings.map((m) => ({ from: m.from, to: m.to })),
    libraries: libraryChoices(source.libraries),
    schedule: source.schedule ?? '',
    parallelMode: source.parallelMode,
    maxImportAgeHours: String(source.maxImportAgeHours),
  };
}

function sameMappings(a: readonly PathMapping[], b: readonly PathMapping[]): boolean {
  return a.length === b.length && a.every((m, i) => m.from === b[i]?.from && m.to === b[i].to);
}

function sameLibraries(a: readonly ImportSourceLibraryView[], b: readonly ImportSourceLibraryView[]): boolean {
  const key = (l: ImportSourceLibraryView) => `${l.sourceLibraryKey}\u0000${l.libraryId}`;
  const left = new Set(a.map(key));
  return a.length === b.length && b.every((l) => left.has(key(l)));
}

/**
 * `PUT /import/sources/{id}`: nur geänderte Felder. Archivierte Quellen schicken nur Pfad-Mapping und Zuordnung (D44),
 * ein geleerter Zeitplan geht als `clearSchedule`.
 */
export function toSourceUpdate(draft: SourceDraft, source: ImportSourceView, acceptNewInstance = false): ImportSourceUpdate {
  const update: ImportSourceUpdate = { clearSchedule: false, acceptNewInstance };
  const mappings = toPathMappings(draft.mappings);
  if (!sameMappings(mappings, source.pathMappings)) update.pathMappings = mappings;
  const libraries = toLibraryMappings(draft.libraries);
  if (!sameLibraries(libraries, source.libraries)) update.libraries = libraries;
  if (source.archivedAt !== null) return update;
  const name = draft.name.trim();
  if (name !== source.name) update.name = name;
  const url = draft.url.trim();
  if (url !== (source.url ?? '')) update.url = url;
  if (draft.token.trim() !== '') update.token = draft.token.trim();
  const schedule = draft.schedule.trim();
  if (schedule === '' && source.schedule !== null) update.clearSchedule = true;
  else if (schedule !== '' && schedule !== source.schedule) update.schedule = schedule;
  if (draft.parallelMode !== source.parallelMode) update.parallelMode = draft.parallelMode;
  const age = Number(draft.maxImportAgeHours);
  if (draft.maxImportAgeHours.trim() !== '' && Number.isInteger(age) && age !== num(source.maxImportAgeHours)) update.maxImportAgeHours = age;
  return update;
}

/** Jüngster ausgeführte Lauf (kein DryRun) einer Liste, neueste zuerst: nur dort gibt es `confirm-baseline` (D95). */
export function latestExecutedRunId(runs: readonly ImportRunView[]): string | null {
  return runs.find((r) => !r.dryRun)?.id ?? null;
}

/** Ob am Bericht die Lese-Lücken bestätigt werden können (D19, D95): nicht bei vorübergehend nicht lesbaren Accounts. */
export function canConfirmBaseline(run: ImportRunView, latestExecutedId: string | null): boolean {
  const report = run.report;
  return (
    report !== null &&
    run.id === latestExecutedId &&
    !run.dryRun &&
    run.status === 'succeeded' &&
    report.baselineNeedsConfirmation &&
    !report.baselineSet &&
    report.accountsUnavailable.length === 0
  );
}

/** Account-Auswahl im Formular: `''` = noch nicht entschieden, `skip` = überspringen, sonst die User-Id. */
export const skipAccount = 'skip';

export function accountChoice(account: ImportAccountView): string {
  if (account.mapped) return account.userId ?? skipAccount;
  return account.suggestedUserId ?? '';
}

/** Zuordnungen für `PUT …/accounts`: nur entschiedene Accounts. */
export function toAccountAssignments(choices: Readonly<Record<string, string>>): ImportAccountAssignment[] {
  return Object.entries(choices)
    .filter(([, choice]) => choice !== '')
    .map(([sourceAccountKey, choice]) => ({ sourceAccountKey, userId: choice === skipAccount ? null : choice }));
}

/**
 * Name eines Accounts im Bericht: aus `accountNames` des Laufs (D100, auch ohne erreichbare Quelle), sonst aus der
 * aktuellen Account-Liste, sonst der Schlüssel.
 */
export function reportAccountName(report: ImportRunReport, key: string, accounts: readonly ImportAccountView[] = []): string {
  return report.accountNames[key] ?? accounts.find((a) => a.sourceAccountKey === key)?.name ?? key;
}

/** Name einer Quell-Bibliothek im Bericht (`sourceLibraryName` des Laufs, D100), sonst der Schlüssel. */
export function reportLibraryName(report: ImportRunReport, key: string): string {
  return report.libraries.find((l) => l.sourceLibraryKey === key)?.sourceLibraryName ?? key;
}
