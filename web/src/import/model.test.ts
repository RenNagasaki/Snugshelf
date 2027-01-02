import { describe, expect, it } from 'vitest';
import {
  accountChoice,
  canConfirmBaseline,
  draftFromSource,
  importPhases,
  selfImportResultKeys,
  latestExecutedRunId,
  parseImportProgress,
  toAccountAssignments,
  toSourceUpdate,
  type ImportRunView,
} from './model';
import { report, run, source } from './testData';
import { supportedLanguages } from '../i18n/index';
import { messagesFor, type Messages } from '../i18n/resources';

function text(messages: Messages, path: string): unknown {
  return path.split('.').reduce<unknown>((node, key) => (typeof node === 'object' && node !== null ? (node as Record<string, unknown>)[key] : undefined), messages);
}

describe('Phasen von import-progress', () => {
  it('jede Phase hat einen Text in jeder Sprache', () => {
    for (const language of supportedLanguages) {
      for (const phase of importPhases) expect({ language, phase, text: typeof text(messagesFor(language), `admin.import.phases.${phase}`) }).toEqual({ language, phase, text: 'string' });
    }
  });
});

describe('Zähler eines Selbst-Imports in der Aufgaben-Liste', () => {
  it('jeder Zähler hat unter jobs.result einen Text in jeder Sprache', () => {
    for (const language of supportedLanguages) {
      for (const key of selfImportResultKeys) expect({ language, key, text: typeof text(messagesFor(language), `jobs.result.${key}`) }).toEqual({ language, key, text: 'string' });
    }
  });
});

describe('error codes of the self-import', () => {
  const codes = ['sign_in_expired', 'sign_in_not_found', 'server_not_configured', 'account_mapped_elsewhere', 'account_skipped', 'account_not_on_server', 'source_rate_limited'];
  const storedCodes = ['token_expired', 'session_not_found', 'server_not_configured', 'account_mapped_elsewhere', 'account_skipped', 'account_not_on_server', 'rate_limited'];

  it.each(supportedLanguages)('every code has a text that names no source in %s, every code stored before the rename keeps its text', (language) => {
    const messages = messagesFor(language);
    for (const code of codes) expect(text(messages, `errors.import.${code}`), code).toMatch(/^(?!.*plex).+\.$/i);
    for (const code of storedCodes) expect(text(messages, `errors.plex.${code}`), code).toMatch(/\.$/);
  });
});

describe('parseImportProgress', () => {
  it('liest das Event und begrenzt den Fortschritt', () => {
    const parsed = parseImportProgress(
      JSON.stringify({ jobId: 'j', runId: 'r', importSourceId: 's', phase: 'states', progress: 1.5, counters: { imported: 3, bad: 'x', parked: '4' } }),
    );
    expect(parsed).toEqual({ jobId: 'j', runId: 'r', importSourceId: 's', phase: 'states', progress: 1, counters: { imported: 3, parked: 4 } });
  });

  it('nimmt Neuabgleiche ohne Lauf und verwirft Unbrauchbares', () => {
    expect(parseImportProgress(JSON.stringify({ jobId: 'j', runId: null, importSourceId: null, phase: 'p', progress: 0.5, counters: {} }))?.runId).toBeNull();
    expect(parseImportProgress('kein json')).toBeNull();
    expect(parseImportProgress(JSON.stringify({ phase: 'p' }))).toBeNull();
  });
});

describe('toSourceUpdate', () => {
  it('schickt ohne Änderung nur die Pflichtfelder', () => {
    expect(toSourceUpdate(draftFromSource(source), source)).toEqual({ clearSchedule: false, acceptNewInstance: false });
  });

  it('schickt nur geänderte Felder, ein geleerter Zeitplan wird clearSchedule', () => {
    const draft = { ...draftFromSource(source), name: ' Neu ', schedule: '', token: 'secret', parallelMode: true, maxImportAgeHours: '12' };
    expect(toSourceUpdate(draft, source, true)).toEqual({
      clearSchedule: true,
      acceptNewInstance: true,
      name: 'Neu',
      token: 'secret',
      parallelMode: true,
      maxImportAgeHours: 12,
    });
  });

  it('nimmt Zuordnung und Pfad-Mapping, leere Zeilen und „nicht importieren“ fallen weg', () => {
    const draft = {
      ...draftFromSource(source),
      mappings: [{ from: ' /data/tv ', to: '/media/tv' }, { from: '', to: '' }],
      libraries: { '1': '', '2': 'lib-2' },
    };
    expect(toSourceUpdate(draft, source)).toEqual({
      clearSchedule: false,
      acceptNewInstance: false,
      pathMappings: [{ from: '/data/tv', to: '/media/tv' }],
      libraries: [{ sourceLibraryKey: '2', libraryId: 'lib-2' }],
    });
  });

  it('schickt bei archivierten Quellen nur Pfad-Mapping und Zuordnung (D44)', () => {
    const archived = { ...source, archivedAt: '2026-11-24T11:00:00Z', url: null };
    const draft = { ...draftFromSource(archived), name: 'Anders', schedule: '', mappings: [] };
    expect(toSourceUpdate(draft, archived)).toEqual({ clearSchedule: false, acceptNewInstance: false, pathMappings: [] });
  });
});

describe('Baseline bestätigen', () => {
  it('nur am jüngsten ausgeführten Lauf, nicht bei vorübergehend nicht lesbaren Accounts', () => {
    const runs = [run('dry', { dryRun: true }), run('new', { report }), run('old', { report })];
    const latest = latestExecutedRunId(runs);
    expect(latest).toBe('new');
    expect(canConfirmBaseline(runs[1] as ImportRunView, latest)).toBe(true);
    expect(canConfirmBaseline(runs[2] as ImportRunView, latest)).toBe(false);
    expect(canConfirmBaseline(run('new', { report: { ...report, accountsUnavailable: ['acc-3'] } }), latest)).toBe(false);
    expect(canConfirmBaseline(run('new', { report: { ...report, baselineSet: true } }), latest)).toBe(false);
    expect(canConfirmBaseline(run('new', { report, status: 'failed' }), latest)).toBe(false);
  });
});

describe('Account-Zuordnung', () => {
  it('belegt mit Zuordnung oder Vorschlag vor und schickt nur Entschiedenes', () => {
    expect(accountChoice({ sourceAccountKey: 'a', name: 'A', access: 'full', mapped: true, userId: null, suggestedUserId: 'u1' })).toBe('skip');
    expect(accountChoice({ sourceAccountKey: 'a', name: 'A', access: 'full', mapped: false, userId: null, suggestedUserId: 'u1' })).toBe('u1');
    expect(accountChoice({ sourceAccountKey: 'a', name: 'A', access: 'full', mapped: false, userId: null, suggestedUserId: null })).toBe('');
    expect(toAccountAssignments({ a: 'u1', b: 'skip', c: '' })).toEqual([
      { sourceAccountKey: 'a', userId: 'u1' },
      { sourceAccountKey: 'b', userId: null },
    ]);
  });
});
