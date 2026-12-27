import { describe, expect, it } from 'vitest';
import { addonName, addonStatuses, canConfirm, canDeleteData, canRemove, contributionEntries, sourceHref, statusTone } from './model';
import { addonView } from './testAddons';

describe('addon model', () => {
  it('names the addon in the UI language, its base language, English, else by id', () => {
    const addon = addonView({ names: { en: 'Books', de: 'Bücher', 'pt-BR': 'Livros' } });
    expect(addonName(addon, 'de')).toBe('Bücher');
    expect(addonName(addon, 'de-AT')).toBe('Bücher');
    expect(addonName(addon, 'pt-BR')).toBe('Livros');
    expect(addonName(addon, 'fr')).toBe('Books');
    expect(addonName(addonView({ names: {} }), 'de')).toBe('org.example.books');
  });

  it('has a tone for every status the API knows', () => {
    expect(addonStatuses).toEqual(['loaded', 'failed', 'disabled', 'missing', 'installed', 'awaitingConfirmation']);
    expect(addonStatuses.map(statusTone)).toEqual(['ok', 'danger', undefined, 'warn', 'info', 'warn']);
  });

  it('offers the confirmation for a waiting installed or pending version only', () => {
    expect(canConfirm(addonView({ status: 'awaitingConfirmation' }))).toBe(true);
    expect(canConfirm(addonView({ pendingVersion: '1.5.0', pendingTrust: 'unsigned', pendingAwaitingConfirmation: true }))).toBe(true);
    expect(canConfirm(addonView({ pendingVersion: '1.5.0', pendingTrust: 'unsigned', pendingAwaitingConfirmation: false }))).toBe(false);
    expect(canConfirm(addonView())).toBe(false);
    expect(canConfirm(addonView({ firstParty: true, status: 'awaitingConfirmation', pendingVersion: '1.5.0', pendingAwaitingConfirmation: true }))).toBe(false);
  });

  it('offers removal for a present third-party addon only', () => {
    expect(canRemove(addonView())).toBe(true);
    expect(canRemove(addonView({ status: 'failed' }))).toBe(true);
    expect(canRemove(addonView({ status: 'missing' }))).toBe(false);
    expect(canRemove(addonView({ id: 'snugshelf.fixture', firstParty: true }))).toBe(false);
  });

  it('offers data deletion for a missing addon that is not waiting for its removal', () => {
    expect(canDeleteData(addonView({ status: 'missing' }))).toBe(true);
    expect(canDeleteData(addonView({ status: 'missing', removePending: true }))).toBe(false);
    expect(canDeleteData(addonView({ status: 'disabled' }))).toBe(false);
    expect(canDeleteData(addonView({ firstParty: true, status: 'missing' }))).toBe(true);
    expect(canDeleteData(addonView({ firstParty: true, status: 'disabled' }))).toBe(false);
  });

  it('lists contributions with values, sorted by key', () => {
    expect(contributionEntries({ routes: ['a'], jobs: [], engines: ['audio-player', 'x'] })).toEqual([
      ['engines', ['audio-player', 'x']],
      ['routes', ['a']],
    ]);
    expect(contributionEntries({})).toEqual([]);
  });

  it('links only http and https sources', () => {
    expect(sourceHref('https://example.org/books')).toBe('https://example.org/books');
    expect(sourceHref('http://example.org/')).toBe('http://example.org/');
    expect(sourceHref('javascript:alert(1)')).toBeNull();
    expect(sourceHref('not a url')).toBeNull();
    expect(sourceHref(null)).toBeNull();
  });
});
