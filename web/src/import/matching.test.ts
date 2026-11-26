import { describe, expect, it } from 'vitest';
import { ApiError, toProblem } from '../api/problem';
import {
  batchEntryErrors,
  canMarkNoMatch,
  canRelease,
  confirmSuggestions,
  eligibleResults,
  itemQuery,
  keepSelected,
  markNoMatch,
  queryEnum,
  targetLibraries,
  type ImportSourceItemView,
} from './matching';
import { source } from './testData';
import { sourceItem } from './testHarness';

describe('manuelle Zuordnung (Modell)', () => {
  it('schickt Enum-Filter in PascalCase und nur gesetzte Werte', () => {
    expect(queryEnum('unmatched')).toBe('Unmatched');
    expect(itemQuery({ status: 'unmatched', matchedBy: 'manual' }, 'c1')).toEqual({ limit: 100, status: 'Unmatched', matchedBy: 'Manual', cursor: 'c1' });
    expect(itemQuery({ status: '', matchedBy: '' }, null)).toEqual({ limit: 100 });
  });

  it('Ziel nur gleicher Art in einer abgebildeten Bibliothek', () => {
    const libraries = targetLibraries(source, '1');
    expect([...libraries]).toEqual(['lib-1']);
    expect(targetLibraries(source, '9').size).toBe(0);
    const card = (id: string, kind: 'movie' | 'show', libraryId: string) =>
      ({ id, kind, libraryId, title: id, year: null, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null, poster: null, userState: {} }) as never;
    const results = eligibleResults([card('a', 'movie', 'lib-1'), card('b', 'show', 'lib-1'), card('c', 'movie', 'lib-2')], sourceItem('s1'), libraries);
    expect(results.map((r) => r.id)).toEqual(['a']);
  });

  it('Sammel-Aktionen: nur eindeutige Vorschläge, ohne Treffer nur, wo es etwas ändert', () => {
    const rows: ImportSourceItemView[] = [
      sourceItem('s1', { suggestions: ['i1'] }),
      sourceItem('s2', { suggestions: ['i1', 'i2'] }),
      sourceItem('s3', { status: 'matched', itemId: 'i3', suggestions: [] }),
      sourceItem('s4', { matchedBy: 'manual' }),
    ];
    expect(confirmSuggestions(rows)).toEqual({ items: [{ sourceItemId: 's1', itemId: 'i1' }], skipped: 3 });
    expect(markNoMatch(rows)).toEqual({
      items: [{ sourceItemId: 's1', itemId: null }, { sourceItemId: 's2', itemId: null }, { sourceItemId: 's3', itemId: null }],
      skipped: 1,
    });
    expect(canMarkNoMatch(rows[3] as ImportSourceItemView)).toBe(false);
    expect(canRelease(rows[3] as ImportSourceItemView)).toBe(true);
    expect(canRelease(rows[0] as ImportSourceItemView)).toBe(false);
  });

  it('liest errors der Sammel-Route aus den Erweiterungen des Fehlers', () => {
    const body = { code: 'import.batch_invalid', errors: [{ sourceItemId: 's1', code: 'import.kind_mismatch' }, { sourceItemId: 2 }, null] };
    expect(batchEntryErrors(new ApiError(toProblem(400, body)))).toEqual([{ sourceItemId: 's1', code: 'import.kind_mismatch' }]);
    expect(batchEntryErrors(new ApiError(toProblem(400, { code: 'import.batch_too_large' })))).toEqual([]);
    expect(batchEntryErrors(new ApiError(toProblem(400, { code: 'import.batch_invalid', errors: 'kaputt' })))).toEqual([]);
    expect(batchEntryErrors(body)).toEqual([]);
  });

  it('behält nur Auswahl, die noch in der Liste steht', () => {
    expect([...keepSelected(new Set(['s1', 'x']), [sourceItem('s1')])]).toEqual(['s1']);
  });
});
