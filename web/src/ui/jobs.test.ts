import { describe, expect, it } from 'vitest';
import { newerJob, parseJobEvent, progressPercent, resultEntries, upsertJob, type JobState, type JobView } from './jobs';

function job(id: string, state: JobState, extra: Partial<JobView> = {}): JobView {
  return {
    id,
    kind: 'scan',
    state,
    targetType: 'Library',
    targetId: null,
    progress: null,
    createdAt: '2026-11-20T10:00:00Z',
    startedAt: null,
    finishedAt: null,
    error: null,
    result: null,
    ...extra,
  };
}

describe('Jobs (Aufgaben-Seite)', () => {
  it('liest das SSE-Event job und verwirft Unbrauchbares', () => {
    const view = job('a', 'running', { progress: 0.5 });
    expect(parseJobEvent(JSON.stringify(view))).toEqual(view);
    expect(parseJobEvent('kein json')).toBeNull();
    expect(parseJobEvent(JSON.stringify({ id: 'a', kind: 'scan', state: 'exploded' }))).toBeNull();
    expect(parseJobEvent('null')).toBeNull();
  });

  it('sortiert Events in die Liste ein, neue vorn, mit Filter fällt ein anderer Zustand heraus', () => {
    const list = [job('b', 'queued'), job('c', 'succeeded')];
    expect(upsertJob(list, job('a', 'queued')).map((j) => j.id)).toEqual(['a', 'b', 'c']);
    const updated = upsertJob(list, job('b', 'running'));
    expect(updated.map((j) => [j.id, j.state])).toEqual([
      ['b', 'running'],
      ['c', 'succeeded'],
    ]);
    expect(upsertJob(list, job('b', 'running'), 'queued').map((j) => j.id)).toEqual(['c']);
    expect(upsertJob(list, job('d', 'failed'), 'queued').map((j) => j.id)).toEqual(['b', 'c']);
  });

  it('ein später Abruf überschreibt kein neueres Event', () => {
    const done = job('a', 'succeeded');
    expect(newerJob(done, job('a', 'queued'))).toBe(done);
    expect(newerJob(job('a', 'queued'), done)).toBe(done);
    const later = job('a', 'running', { progress: 0.7 });
    expect(newerJob(job('a', 'running', { progress: 0.2 }), later)).toBe(later);
    expect(newerJob(null, later)).toBe(later);
    expect(newerJob(later, null)).toBe(later);
  });

  it('Fortschritt als Zahl oder Text, begrenzt auf 0 bis 100', () => {
    expect(progressPercent(null)).toBeNull();
    expect(progressPercent(0.456)).toBe(46);
    expect(progressPercent('0.5')).toBe(50);
    expect(progressPercent(1.7)).toBe(100);
    expect(progressPercent('NaN')).toBeNull();
  });

  it('Zähler aus Job.Result (D65) sortiert und formatiert, int64 auch als Text', () => {
    expect(resultEntries(null, 'en')).toEqual([]);
    expect(resultEntries({ 'scan.added': 1200, 'admin-notices': '12', big: '9007199254740993' }, 'en')).toEqual([
      ['admin-notices', '12'],
      ['big', '9007199254740993'],
      ['scan.added', '1,200'],
    ]);
  });
});
