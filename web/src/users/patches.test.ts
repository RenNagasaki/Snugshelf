import { describe, expect, it } from 'vitest';
import type { UserView } from '../api/client';
import { quotaPatch, quotasPatch } from './patches';

describe('request quota body (D146)', () => {
  it('sets both values within the bounds, clears with both empty and refuses anything else', () => {
    expect(quotaPatch('movie', '5', '7')).toEqual({ movieQuota: { limit: 5, days: 7 } });
    expect(quotaPatch('show', ' 1000 ', '365')).toEqual({ showQuota: { limit: 1000, days: 365 } });
    expect(quotaPatch('show', '1', '1')).toEqual({ showQuota: { limit: 1, days: 1 } });
    expect(quotaPatch('movie', '', ' ')).toEqual({ clearMovieQuota: true });
    expect(quotaPatch('show', '', '')).toEqual({ clearShowQuota: true });
    expect([quotaPatch('movie', '0', '7'), quotaPatch('movie', '5', '400'), quotaPatch('movie', '5', ''), quotaPatch('movie', '1001', '7'), quotaPatch('movie', '2.5', '7')]).toEqual([
      null, null, null, null, null,
    ]);
  });
});

describe('one Save for both quotas', () => {
  const stored = { movieQuota: null, showQuota: { limit: 3, days: 7 } } as unknown as UserView;

  it('sends only the changed kind, both when both changed, nothing without a change', () => {
    expect(quotasPatch(stored, { limit: '5', days: '30' }, { limit: '3', days: '7' })).toEqual({ movieQuota: { limit: 5, days: 30 } });
    expect(quotasPatch(stored, { limit: '', days: '' }, { limit: '', days: '' })).toEqual({ clearShowQuota: true });
    expect(quotasPatch(stored, { limit: '2', days: '1' }, { limit: '4', days: '7' })).toEqual({
      movieQuota: { limit: 2, days: 1 },
      showQuota: { limit: 4, days: 7 },
    });
    expect(quotasPatch(stored, { limit: '', days: '' }, { limit: ' 3', days: '7 ' })).toEqual({});
  });

  it('refuses when a changed kind is invalid, even if the other one is valid', () => {
    expect(quotasPatch(stored, { limit: '5', days: '30' }, { limit: '0', days: '7' })).toBeNull();
    expect(quotasPatch(stored, { limit: '5', days: '' }, { limit: '3', days: '7' })).toBeNull();
  });
});
