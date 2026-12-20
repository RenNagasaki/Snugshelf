import { arrManaged, hasSeriesLibrary, type ArrCoverage, type LibraryTypes, type LibraryView } from '../ui/libraries';
import { canonicalTree, draftTree, toConditionNode, usesField, validateTree, type ConditionVocabulary, type DraftGroup, type TreeError } from './conditions';
import { toNumber, type CleanupAction, type CleanupRuleInput, type CleanupRuleUser, type CleanupRuleView, type CleanupScope, type CleanupUserSet } from './model';

/** Formularstand einer Regel. Zahlen als Text, leer = nicht gesetzt. */
export interface RuleDraft {
  readonly name: string;
  readonly enabled: boolean;
  readonly libraryIds: readonly string[];
  readonly scope: CleanupScope;
  readonly action: CleanupAction;
  readonly graceDays: string;
  readonly schedule: string;
  readonly maxItemsPerRun: string;
  /** Eingabe in GB (dezimal), gesendet in Bytes. */
  readonly maxGbPerRun: string;
  readonly excludeGuests: boolean;
  readonly activePlaybackDays: string;
  readonly excludeContinuing: boolean;
  readonly userSet: CleanupUserSet;
  readonly users: readonly CleanupRuleUser[];
  readonly conditions: DraftGroup;
}

/** Feld im Formular, an dem ein Fehler steht (lokal oder aus dem Code des Servers). */
export type RuleField = 'name' | 'libraryIds' | 'scope' | 'action' | 'graceDays' | 'schedule' | 'limits' | 'activePlaybackDays' | 'users' | 'conditions';

export interface FieldError {
  readonly field: RuleField;
  readonly key: string;
}

const bytesPerGb = 1e9;

function gbText(bytes: number | string | null): string {
  if (bytes == null) return '';
  return String(Math.round((toNumber(bytes) / bytesPerGb) * 1000) / 1000);
}

export function draftFromRule(rule: CleanupRuleView): RuleDraft {
  return {
    name: rule.name,
    enabled: rule.enabled,
    libraryIds: [...rule.libraryIds],
    scope: rule.scope,
    action: rule.action ?? 'notifyOnly',
    graceDays: String(rule.graceDays),
    schedule: rule.schedule ?? '',
    maxItemsPerRun: rule.maxItemsPerRun == null ? '' : String(rule.maxItemsPerRun),
    maxGbPerRun: gbText(rule.maxBytesPerRun),
    excludeGuests: rule.excludeGuests,
    activePlaybackDays: String(rule.activePlaybackDays),
    excludeContinuing: rule.excludeContinuing,
    userSet: rule.userSet,
    users: rule.users.map((u) => ({ userId: u.userId, mode: u.mode })),
    conditions: draftTree(rule.conditions),
  };
}

const isInt = (text: string, min: number, max: number) => /^\d+$/.test(text.trim()) && Number(text) >= min && Number(text) <= max;

/** Lokale Prüfung vor Speichern und Vorschau. Der Server bleibt maßgeblich. */
export function validateDraft(vocabulary: ConditionVocabulary, draft: RuleDraft): { fields: FieldError[]; tree: TreeError[] } {
  const fields: FieldError[] = [];
  if (draft.name.trim() === '' || draft.name.trim().length > 128) fields.push({ field: 'name', key: 'errors.cleanup.rule.name_invalid' });
  if (draft.libraryIds.length === 0) fields.push({ field: 'libraryIds', key: 'admin.cleanup.editor.invalid.libraries' });
  if (!isInt(draft.graceDays, 0, 3650)) fields.push({ field: 'graceDays', key: 'admin.cleanup.editor.invalid.days' });
  if (!isInt(draft.activePlaybackDays, 0, 3650)) fields.push({ field: 'activePlaybackDays', key: 'admin.cleanup.editor.invalid.days' });
  const gb = draft.maxGbPerRun.trim();
  if ((draft.maxItemsPerRun.trim() !== '' && !isInt(draft.maxItemsPerRun, 1, 2_147_483_647)) || (gb !== '' && !(Number(gb) > 0 && Number.isFinite(Number(gb)))))
    fields.push({ field: 'limits', key: 'errors.cleanup.rule.limits_invalid' });
  if (draft.userSet === 'explicit' && (draft.users.length === 0 || draft.users.some((u) => u.mode !== 'include')))
    fields.push({ field: 'users', key: 'errors.cleanup.rule.user_invalid' });
  if (draft.action === 'moveToTrash' && usesField(draft.conditions, 'diskFreePercent')) fields.push({ field: 'action', key: 'errors.cleanup.rule.action_invalid' });
  return { fields, tree: validateTree(vocabulary, draft.conditions, draft.scope) };
}

/**
 * Body für `PUT /cleanup/rules/{id}` (auch als Entwurf der Vorschau). Limits (D115): unverändert = Feld fehlt, geleert =
 * `clearMaxItemsPerRun`/`clearMaxBytesPerRun: true` ohne Wert, sonst der Wert. `schedule` leeren = `""`. User als
 * ganze Liste (`[]` leert sie). Ohne `before` (Anlegen) fehlen leere Limits einfach.
 */
export function toRuleInput(vocabulary: ConditionVocabulary, draft: RuleDraft, before?: CleanupRuleView): CleanupRuleInput {
  const original = before === undefined ? undefined : draftFromRule(before);
  const input: CleanupRuleInput = {
    name: draft.name.trim(),
    enabled: draft.enabled,
    libraryIds: [...draft.libraryIds],
    scope: draft.scope,
    action: draft.action,
    graceDays: Number(draft.graceDays),
    excludeGuests: draft.excludeGuests,
    activePlaybackDays: Number(draft.activePlaybackDays),
    excludeContinuing: draft.excludeContinuing,
    userSet: draft.userSet,
    users: draft.users.map((u) => ({ userId: u.userId, mode: u.mode })),
    conditions: toConditionNode(vocabulary, draft.conditions),
  };
  if (before !== undefined) input.version = before.version;
  const schedule = draft.schedule.trim();
  if (schedule !== '') input.schedule = schedule;
  else if (before?.schedule != null) input.schedule = '';
  const items = draft.maxItemsPerRun.trim();
  if (items !== (original?.maxItemsPerRun ?? '')) {
    if (items === '') input.clearMaxItemsPerRun = true;
    else input.maxItemsPerRun = Number(items);
  }
  const gb = draft.maxGbPerRun.trim();
  if (gb !== (original?.maxGbPerRun ?? '')) {
    if (gb === '') input.clearMaxBytesPerRun = true;
    else input.maxBytesPerRun = Math.round(Number(gb) * bytesPerGb);
  }
  return input;
}

const sortedSet = (values: readonly string[]) => [...new Set(values)].sort().join(',');
const usersKey = (users: readonly CleanupRuleUser[]) => sortedSet(users.map((u) => `${u.userId}:${u.mode}`));

/**
 * Ändert der Entwurf, was eine scharfe Regel trifft? Wie `CleanupRuleService.Matching`: alles außer `name`, `enabled`,
 * `schedule`; Bibliotheken und User als Menge. Ein entferntes Limit (D115) zählt.
 */
export function changesMatching(vocabulary: ConditionVocabulary, before: CleanupRuleView, draft: RuleDraft): boolean {
  const input = toRuleInput(vocabulary, draft, before);
  const maxItems = input.clearMaxItemsPerRun === true ? null : input.maxItemsPerRun ?? before.maxItemsPerRun;
  const maxBytes = input.clearMaxBytesPerRun === true ? null : input.maxBytesPerRun ?? before.maxBytesPerRun;
  return (
    draft.scope !== before.scope ||
    draft.action !== before.action ||
    canonicalTree(input.conditions) !== canonicalTree(before.conditions) ||
    draft.userSet !== before.userSet ||
    draft.excludeGuests !== before.excludeGuests ||
    Number(draft.activePlaybackDays) !== toNumber(before.activePlaybackDays) ||
    draft.excludeContinuing !== before.excludeContinuing ||
    Number(draft.graceDays) !== toNumber(before.graceDays) ||
    (maxItems == null ? null : toNumber(maxItems)) !== (before.maxItemsPerRun == null ? null : toNumber(before.maxItemsPerRun)) ||
    (maxBytes == null ? null : toNumber(maxBytes)) !== (before.maxBytesPerRun == null ? null : toNumber(before.maxBytesPerRun)) ||
    sortedSet(draft.libraryIds) !== sortedSet(before.libraryIds) ||
    usersKey(draft.users) !== usersKey(before.users)
  );
}

/** Vergleichsform des Entwurfs (ohne Knoten-IDs, Mengen sortiert): ungespeicherte Änderungen = andere Form als der Stand. */
export function draftSnapshot(vocabulary: ConditionVocabulary, draft: RuleDraft): string {
  return JSON.stringify({
    ...draft,
    libraryIds: [...draft.libraryIds].sort(),
    users: [...draft.users].map((u) => `${u.userId}:${u.mode}`).sort(),
    conditions: canonicalTree(toConditionNode(vocabulary, draft.conditions)),
  });
}

/** Wechsel der Zählmenge: `explicit` kennt nur `include`, die `exclude`-Einträge fallen weg (`dropped` für den Hinweis). */
export function switchUserSet(draft: RuleDraft, userSet: CleanupUserSet): { draft: RuleDraft; dropped: number } {
  if (userSet === 'explicit') {
    const kept = draft.users.filter((u) => u.mode === 'include');
    return { draft: { ...draft, userSet, users: kept }, dropped: draft.users.length - kept.length };
  }
  return { draft: { ...draft, userSet }, dropped: 0 };
}

/** Scopes passend zum Bibliothekstyp (`CleanupRuleService.ApplyAsync`): gemischt nur `mediaVersion`. */
export function scopesFor(libraries: readonly Pick<LibraryView, 'type'>[], types: LibraryTypes | undefined): CleanupScope[] {
  const names = new Set(libraries.map((l) => l.type));
  if (names.size === 0) return ['movie', 'show', 'season', 'episode', 'mediaVersion'];
  if (names.size > 1) return ['mediaVersion'];
  return hasSeriesLibrary(libraries, types) ? ['show', 'season', 'episode', 'mediaVersion'] : ['movie', 'mediaVersion'];
}

/** `scope` bleibt, wenn er passt, sonst der erste passende (Vorlage mit Scope `movie` auf einer Serien-Bibliothek → `show`). */
export function fitScope(scope: CleanupScope, libraries: readonly Pick<LibraryView, 'type'>[], types: LibraryTypes | undefined): CleanupScope {
  const allowed = scopesFor(libraries, types);
  return allowed.includes(scope) ? scope : (allowed[0] ?? scope);
}

type LibraryIds = readonly Pick<LibraryView, 'id'>[];

const allArr = (libraries: LibraryIds, coverage: ArrCoverage | undefined) =>
  libraries.length > 0 && libraries.every((l) => arrManaged(l.id, coverage) === 'managed');

/**
 * Suggestion on create (DELETION_RULES actions, D145): every library *arr-managed -> `deleteViaArr`, otherwise
 * `moveToTrash`; with the trigger `diskFreePercent` (the trash frees no space) `deleteFiles`.
 */
export function defaultAction(libraries: LibraryIds, coverage: ArrCoverage | undefined, usesDiskFree: boolean): CleanupAction {
  if (allArr(libraries, coverage)) return 'deleteViaArr';
  return usesDiskFree ? 'deleteFiles' : 'moveToTrash';
}

/**
 * Whether the action fits these libraries and conditions: the reason as a text key, otherwise `null`. `deleteViaArr` is
 * blocked only by a library no instance covers for sure; with unknown coverage the server decides on arming.
 */
export function actionBlocked(action: CleanupAction, libraries: LibraryIds, coverage: ArrCoverage | undefined, conditions: DraftGroup): string | null {
  if (action === 'deleteViaArr' && (libraries.length === 0 || libraries.some((l) => arrManaged(l.id, coverage) === 'unmanaged'))) {
    return 'admin.cleanup.editor.actionNotes.arrMissing';
  }
  if (action === 'moveToTrash' && usesField(conditions, 'diskFreePercent')) return 'admin.cleanup.editor.actionNotes.trashDiskFree';
  return null;
}

/** Warning for *arr-managed libraries with direct deletion or the trash: *arr would download the file again. */
export const arrWarning = (action: CleanupAction, libraries: LibraryIds, coverage: ArrCoverage | undefined) =>
  (action === 'deleteFiles' || action === 'moveToTrash') && libraries.some((l) => arrManaged(l.id, coverage) === 'managed');

/** Note for `deleteViaArr` while an instance did not answer and the coverage of a chosen library is open. */
export const arrUnknown = (action: CleanupAction, libraries: LibraryIds, coverage: ArrCoverage | undefined) =>
  action === 'deleteViaArr' && coverage !== undefined && libraries.some((l) => arrManaged(l.id, coverage) === 'unknown');

/** Feld zum Fehlercode des Servers beim Speichern, Anlegen oder in der Vorschau. */
export function fieldOfCode(code: string | null): RuleField | null {
  switch (code) {
    case 'cleanup.rule.name_invalid':
    case 'cleanup.rule.name_taken':
      return 'name';
    case 'cleanup.rule.scope_invalid':
      return 'scope';
    case 'cleanup.rule.action_invalid':
      return 'action';
    case 'cleanup.rule.schedule_invalid':
      return 'schedule';
    case 'cleanup.rule.library_invalid':
      return 'libraryIds';
    case 'cleanup.rule.user_invalid':
      return 'users';
    case 'cleanup.rule.limits_invalid':
      return 'limits';
    case 'cleanup.rule.condition_invalid':
      return 'conditions';
    default:
      return null;
  }
}
