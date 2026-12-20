import { describe, expect, it } from 'vitest';
import { newLeaf, specOf, suggestionsFor, validateTree, treeErrorFromPath, fieldsFor, opsFor, draftTree, toConditionNode, type DraftGroup } from './conditions';
import {
  actionBlocked,
  arrUnknown,
  arrWarning,
  changesMatching,
  defaultAction,
  draftFromRule,
  draftSnapshot,
  fitScope,
  scopesFor,
  switchUserSet,
  toRuleInput,
  validateDraft,
  type RuleDraft,
} from './ruleForm';
import { arrMovies, coverageList, coverageOf, library, movies, rule, shows, vocabulary as v } from './testData';
import { libraryTypesByName } from '../ui/testLibraryTypes';

const spec = (field: string) => {
  const found = specOf(v, field);
  if (found === undefined) throw new Error(field);
  return found;
};
const base = rule({ maxItemsPerRun: 10, maxBytesPerRun: 50_000_000_000, schedule: '0 3 * * *' });
const edit = (over: Partial<RuleDraft>) => ({ ...draftFromRule(base), ...over });

describe('ruleForm: Formular ↔ CleanupRuleInput', () => {
  it('Hin- und Rückweg ohne Änderung: gleiche Werte, Limits und Zeitplan fehlen nicht unerwartet', () => {
    const draft = draftFromRule(base);
    expect(draft.maxGbPerRun).toBe('50');
    expect(draft.maxItemsPerRun).toBe('10');
    const input = toRuleInput(v, draft, base);
    expect(input).toEqual({
      name: 'Old films',
      enabled: true,
      libraryIds: ['lib-1'],
      scope: 'movie',
      action: 'moveToTrash',
      graceDays: 7,
      excludeGuests: true,
      activePlaybackDays: 7,
      excludeContinuing: false,
      userSet: 'automatic',
      users: [],
      conditions: { group: 'and', children: [{ field: 'addedDaysAgo', op: '>', value: 90 }] },
      version: 3,
      schedule: '0 3 * * *',
    });
    expect(changesMatching(v, base, draft)).toBe(false);
  });

  it('GB ↔ Bytes: 1,5 GB werden 1.500.000.000 Bytes', () => {
    const input = toRuleInput(v, edit({ maxGbPerRun: '1.5' }), base);
    expect(input.maxBytesPerRun).toBe(1_500_000_000);
    expect(input.clearMaxBytesPerRun).toBeUndefined();
    expect(draftFromRule(rule({ maxBytesPerRun: '2500000000' })).maxGbPerRun).toBe('2.5');
  });

  it('geleertes Limit sendet nur das Flag, nie Wert und Flag zusammen (D115)', () => {
    const input = toRuleInput(v, edit({ maxItemsPerRun: '', maxGbPerRun: '' }), base);
    expect(input.clearMaxItemsPerRun).toBe(true);
    expect(input.clearMaxBytesPerRun).toBe(true);
    expect('maxItemsPerRun' in input).toBe(false);
    expect('maxBytesPerRun' in input).toBe(false);
  });

  it('unverändertes Limit fehlt im Body, ein geändertes kommt ohne Flag', () => {
    const unchanged = toRuleInput(v, draftFromRule(base), base);
    for (const key of ['maxItemsPerRun', 'maxBytesPerRun', 'clearMaxItemsPerRun', 'clearMaxBytesPerRun']) expect(key in unchanged).toBe(false);
    const changed = toRuleInput(v, edit({ maxItemsPerRun: '5' }), base);
    expect(changed.maxItemsPerRun).toBe(5);
    expect('clearMaxItemsPerRun' in changed).toBe(false);
  });

  it('Zeitplan leeren sendet "", leer ohne gespeicherten Zeitplan fehlt', () => {
    expect(toRuleInput(v, edit({ schedule: ' ' }), base).schedule).toBe('');
    expect('schedule' in toRuleInput(v, draftFromRule(rule()), rule())).toBe(false);
  });

  it('feste Auswahl erzeugt nie exclude: der Wechsel verwirft sie und meldet die Zahl', () => {
    const draft = edit({ users: [{ userId: 'u1', mode: 'include' }, { userId: 'u2', mode: 'exclude' }] });
    const switched = switchUserSet(draft, 'explicit');
    expect(switched.dropped).toBe(1);
    expect(switched.draft.users).toEqual([{ userId: 'u1', mode: 'include' }]);
    expect(toRuleInput(v, switched.draft, base).users).toEqual([{ userId: 'u1', mode: 'include' }]);
    expect(switchUserSet(draft, 'automatic').dropped).toBe(0);
  });

  it('feste Auswahl ohne User ist lokal ungültig', () => {
    expect(validateDraft(v, edit({ userSet: 'explicit', users: [] })).fields).toEqual([{ field: 'users', key: 'errors.cleanup.rule.user_invalid' }]);
  });

  const covered = coverageOf(coverageList);
  /** Shows does not answer from Sonarr: no instance covers it, but one did not answer. */
  const showsOpen = coverageOf([...coverageList.filter((c) => c.libraryId !== 'lib-2'), { libraryId: 'lib-2', kind: 'sonarr', instanceIds: [], complete: false }]);

  it('suggested action from the coverage: every library *arr-managed -> deleteViaArr, otherwise moveToTrash, with diskFreePercent deleteFiles', () => {
    expect(defaultAction([arrMovies], covered, false)).toBe('deleteViaArr');
    expect(defaultAction([arrMovies, movies], covered, false)).toBe('moveToTrash');
    expect(defaultAction([movies], covered, false)).toBe('moveToTrash');
    expect(defaultAction([movies], covered, true)).toBe('deleteFiles');
    expect(defaultAction([arrMovies], undefined, false)).toBe('moveToTrash');
    expect(defaultAction([arrMovies, shows], showsOpen, false)).toBe('moveToTrash');
  });

  it('deleteViaArr blocked only by a library no instance covers for sure, the reload warning only for covered libraries', () => {
    const tree = draftTree(null);
    expect(actionBlocked('deleteViaArr', [arrMovies, movies], covered, tree)).toBe('admin.cleanup.editor.actionNotes.arrMissing');
    expect(actionBlocked('deleteViaArr', [arrMovies], covered, tree)).toBeNull();
    expect(actionBlocked('deleteViaArr', [], covered, tree)).toBe('admin.cleanup.editor.actionNotes.arrMissing');
    expect(actionBlocked('deleteViaArr', [arrMovies, shows], showsOpen, tree)).toBeNull();
    expect(actionBlocked('deleteViaArr', [movies], undefined, tree)).toBeNull();
    expect(arrWarning('deleteFiles', [arrMovies], covered)).toBe(true);
    expect(arrWarning('moveToTrash', [movies, arrMovies], covered)).toBe(true);
    expect(arrWarning('deleteViaArr', [arrMovies], covered)).toBe(false);
    expect(arrWarning('moveToTrash', [movies], covered)).toBe(false);
    expect(arrWarning('moveToTrash', [arrMovies], undefined)).toBe(false);
  });

  it('a library missing from the coverage or behind a silent instance is unknown, noted only for deleteViaArr once loaded', () => {
    expect(arrUnknown('deleteViaArr', [arrMovies, shows], showsOpen)).toBe(true);
    expect(arrUnknown('deleteViaArr', [library({ id: 'lib-new' })], covered)).toBe(true);
    expect(arrUnknown('deleteViaArr', [arrMovies, movies], covered)).toBe(false);
    expect(arrUnknown('moveToTrash', [shows], showsOpen)).toBe(false);
    expect(arrUnknown('deleteViaArr', [shows], undefined)).toBe(false);
  });

  it('moveToTrash gesperrt, solange der Baum diskFreePercent enthält', () => {
    const tree: DraftGroup = { ...draftTree(null), children: [newLeaf(v, spec('diskFreePercent'), true)] };
    expect(actionBlocked('moveToTrash', [movies], undefined, tree)).toBe('admin.cleanup.editor.actionNotes.trashDiskFree');
    expect(validateDraft(v, edit({ conditions: tree, action: 'moveToTrash' })).fields).toContainEqual({ field: 'action', key: 'errors.cleanup.rule.action_invalid' });
    expect(actionBlocked('deleteFiles', [movies], undefined, tree)).toBeNull();
  });

  it('Scope passend zum Bibliothekstyp, eine Vorlage mit movie wird auf Serien zu show', () => {
    const types = libraryTypesByName();
    expect(scopesFor([movies], types)).toEqual(['movie', 'mediaVersion']);
    expect(scopesFor([shows], types)).toEqual(['show', 'season', 'episode', 'mediaVersion']);
    expect(scopesFor([movies, shows], types)).toEqual(['mediaVersion']);
    expect(fitScope('movie', [shows], types)).toBe('show');
    expect(fitScope('episode', [shows], types)).toBe('episode');
  });

  it('Snapshot ignoriert Reihenfolge der Bibliotheken und Knoten-IDs', () => {
    const a = edit({ libraryIds: ['lib-1', 'lib-2'] });
    const b = { ...edit({ libraryIds: ['lib-2', 'lib-1'] }), conditions: draftTree(base.conditions) };
    expect(draftSnapshot(v, a)).toBe(draftSnapshot(v, b));
    expect(draftSnapshot(v, a)).not.toBe(draftSnapshot(v, edit({ graceDays: '8' })));
  });
});

describe('changesMatching (wie CleanupRuleService.Matching)', () => {
  const cases: [string, Partial<RuleDraft>, boolean][] = [
    ['Name', { name: 'Neu' }, false],
    ['Aktiviert', { enabled: false }, false],
    ['Zeitplan', { schedule: '0 5 * * *' }, false],
    ['Scope', { scope: 'mediaVersion' }, true],
    ['Aktion', { action: 'deleteFiles' }, true],
    ['Zählmenge', { userSet: 'explicit', users: [{ userId: 'u1', mode: 'include' }] }, true],
    ['Gäste', { excludeGuests: false }, true],
    ['aktive Wiedergabe', { activePlaybackDays: '3' }, true],
    ['laufende Serien', { excludeContinuing: true }, true],
    ['Schonfrist', { graceDays: '14' }, true],
    ['Limit Items', { maxItemsPerRun: '11' }, true],
    ['Limit Items entfernt (D115)', { maxItemsPerRun: '' }, true],
    ['Limit Bytes entfernt (D115)', { maxGbPerRun: '' }, true],
    ['Bibliotheken', { libraryIds: ['lib-1', 'lib-2'] }, true],
    ['User', { users: [{ userId: 'u1', mode: 'exclude' }] }, true],
  ];
  for (const [label, over, expected] of cases) {
    it(`${label} → ${String(expected)}`, () => {
      expect(changesMatching(v, base, edit(over))).toBe(expected);
    });
  }

  it('Bedingungen: geänderter Wert zählt, Reihenfolge der Bibliotheken und User nicht', () => {
    const tree = draftTree({ group: 'and', children: [{ field: 'addedDaysAgo', op: '>', value: 91 }] });
    expect(changesMatching(v, base, edit({ conditions: tree }))).toBe(true);
    const withUsers = rule({ libraryIds: ['a', 'b'], users: [{ userId: 'u1', mode: 'include' }, { userId: 'u2', mode: 'exclude' }] });
    const reordered = { ...draftFromRule(withUsers), libraryIds: ['b', 'a'], users: [{ userId: 'u2', mode: 'exclude' as const }, { userId: 'u1', mode: 'include' as const }] };
    expect(changesMatching(v, withUsers, reordered)).toBe(false);
  });
});

describe('Bedingungsbaum: Vokabular und Prüfung', () => {
  it('Operatoren passen zum Feld', () => {
    expect(specOf(v, 'lastPlayedDaysAgo')?.ops).toEqual(['>', '<', 'never']);
    expect(specOf(v, 'watchedDaysAgo')?.ops).toEqual(['>']);
    expect(specOf(v, 'playCount')?.ops).toEqual(['=', '<', '>']);
    expect(opsFor(spec('tag'), false)).toEqual(['in']);
    expect(opsFor(spec('tag'), true)).toEqual(['in', 'notIn']);
  });

  it('Menü ohne diskFreePercent in Untergruppen und ohne hasNewerVersion außerhalb mediaVersion', () => {
    const fields = (scope: Parameters<typeof fieldsFor>[1], top: boolean) => fieldsFor(v, scope, top).map((f) => f.field);
    expect(fields('movie', true)).toContain('diskFreePercent');
    expect(fields('movie', false)).not.toContain('diskFreePercent');
    expect(fields('movie', false)).toContain('tag');
    expect(fields('movie', true)).not.toContain('hasNewerVersion');
    expect(fields('mediaVersion', false)).toContain('hasNewerVersion');
  });

  it('Vorschläge je Listen-Feld aus der Facette, die das Vokabular nennt, über alle Bibliotheken vereinigt', () => {
    const one = { genres: [{ value: 'Drama', count: 1 }], tags: [{ value: 'Kult', count: 2 }], collections: [] };
    const two = { genres: [{ value: 'Action', count: 1 }, { value: 'Drama', count: 4 }], tags: [], collections: [{ value: 'Saga', count: 1 }] };
    const suggestions = suggestionsFor(v, [one, two]);
    expect(suggestions.get('genre')).toEqual(['Action', 'Drama']);
    expect(suggestions.get('tag')).toEqual(['Kult']);
    expect(suggestions.get('collection')).toEqual(['Saga']);
    expect(suggestions.has('sizeGb')).toBe(false);
    expect(suggestionsFor(v, []).get('tag')).toEqual([]);
  });

  it('never ohne Wert, Listen kommagetrennt, Zahlen als Zahl', () => {
    const tree = draftTree({
      group: 'and',
      children: [
        { field: 'lastPlayedDaysAgo', op: 'never' },
        { field: 'genre', op: 'in', value: ['Horror', 'Drama'] },
        { field: 'hasNewerVersion', op: '=', value: true },
      ],
    });
    expect(toConditionNode(v, tree)).toEqual({
      group: 'and',
      children: [
        { field: 'lastPlayedDaysAgo', op: 'never' },
        { field: 'genre', op: 'in', value: ['Horror', 'Drama'] },
        { field: 'hasNewerVersion', op: '=', value: true },
      ],
    });
  });

  it('eine einzelne Bedingung als Wurzel wird zur and-Gruppe', () => {
    expect(toConditionNode(v, draftTree({ field: 'sizeGb', op: '<', value: 1 }))).toEqual({ group: 'and', children: [{ field: 'sizeGb', op: '<', value: 1 }] });
  });

  it('prüft Zahlbereich, Liste, oberste Ebene und Scope mit Pfad wie der Server', () => {
    const tree = draftTree({
      group: 'and',
      children: [
        { field: 'sizeGb', op: '<', value: 2_000_000 },
        { group: 'or', children: [{ field: 'tag', op: 'notIn', value: ['archiv'] }, { field: 'genre', op: 'in', value: [] }] },
        { field: 'hasNewerVersion', op: '=', value: true },
      ],
    });
    expect(validateTree(v, tree, 'movie')).toEqual([
      { path: 'children[0]', part: 'value', key: 'admin.cleanup.tree.invalid.number' },
      { path: 'children[1].children[0]', part: 'op', key: 'admin.cleanup.tree.invalid.topLevel' },
      { path: 'children[1].children[1]', part: 'value', key: 'admin.cleanup.tree.invalid.stringList' },
      { path: 'children[2]', part: 'field', key: 'admin.cleanup.tree.invalid.field' },
    ]);
  });

  it('Tiefe 5 und 100 Knoten', () => {
    let deep: object = { field: 'sizeGb', op: '<', value: 1 };
    for (let i = 0; i < 5; i++) deep = { group: 'and', children: [deep] };
    expect(validateTree(v, draftTree(deep), 'movie')[0]?.key).toBe('admin.cleanup.tree.invalid.depth');
    const wide = draftTree({ group: 'and', children: Array.from({ length: 100 }, () => ({ field: 'sizeGb', op: '<', value: 1 })) });
    expect(validateTree(v, wide, 'movie')[0]).toEqual({ path: '', part: null, key: 'admin.cleanup.tree.invalid.nodes' });
  });

  it('Fehlerpfad des Servers ohne Präfix: Teil, Knoten oder ganzer Baum', () => {
    expect(treeErrorFromPath('children[1].op')).toEqual({ path: 'children[1]', part: 'op', key: null });
    expect(treeErrorFromPath('children[0].children[2].value')).toEqual({ path: 'children[0].children[2]', part: 'value', key: null });
    expect(treeErrorFromPath('children[0].children[1]')).toEqual({ path: 'children[0].children[1]', part: null, key: null });
    expect(treeErrorFromPath('')).toEqual({ path: '', part: null, key: null });
    expect(treeErrorFromPath('children[3].group')).toEqual({ path: 'children[3]', part: null, key: null });
  });
});
