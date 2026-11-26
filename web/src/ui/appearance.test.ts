import { describe, expect, it } from 'vitest';
import { initials } from '../routes/root';
import { applyAppearance, cacheAppearance, defaultAppearance, normalizeAppearance, readCachedAppearance } from './appearance';

class MemoryStorage {
  private readonly values = new Map<string, string>();

  getItem(key: string) {
    return this.values.get(key) ?? null;
  }

  setItem(key: string, value: string) {
    this.values.set(key, value);
  }
}

describe('normalizeAppearance', () => {
  it('keeps known keys', () => {
    const view = { accent: 'honey', mode: 'light', corners: 'soft', headings: 'neutral', serverName: 'Daheim', homeHero: false };

    expect(normalizeAppearance(view)).toEqual(view);
  });

  it('falls back to the default for keys of a newer server and missing values', () => {
    expect(normalizeAppearance({ accent: 'ultraviolet', mode: 'dim', corners: 'blob', headings: 'script' })).toEqual(defaultAppearance);
    expect(normalizeAppearance(null)).toEqual(defaultAppearance);
  });

  it('treats a blank name as no name and trims it', () => {
    expect(normalizeAppearance({ serverName: '   ' }).serverName).toBeNull();
    expect(normalizeAppearance({ serverName: ' Kino ' }).serverName).toBe('Kino');
  });
});

describe('applyAppearance', () => {
  it('writes the data attributes that styles.css reads', () => {
    const root = document.createElement('html');

    applyAppearance({ ...defaultAppearance, accent: 'mint', mode: 'light', corners: 'square', headings: 'neutral' }, root);

    expect(Object.fromEntries(Object.entries(root.dataset))).toEqual({ accent: 'mint', mode: 'light', corners: 'square', headings: 'neutral' });
  });

  it('never writes an unknown key', () => {
    const root = document.createElement('html');

    applyAppearance({ ...defaultAppearance, accent: '"><script>' }, root);

    expect(root.dataset.accent).toBe('lilac');
  });
});

describe('cached appearance', () => {
  it('round-trips through the storage', () => {
    const storage = new MemoryStorage();
    const view = { ...defaultAppearance, accent: 'pink', serverName: 'Kino' };

    cacheAppearance(view, storage);

    expect(readCachedAppearance(storage)).toEqual(view);
  });

  it('uses the default without storage, without entry or with a broken entry', () => {
    const broken = new MemoryStorage();
    broken.setItem('snugshelf-appearance', '{not json');

    expect(readCachedAppearance(null)).toEqual(defaultAppearance);
    expect(readCachedAppearance(new MemoryStorage())).toEqual(defaultAppearance);
    expect(readCachedAppearance(broken)).toEqual(defaultAppearance);
  });

  it('survives a storage that throws on write', () => {
    const full = { setItem: () => { throw new Error('QuotaExceededError'); } };

    expect(() => { cacheAppearance(defaultAppearance, full); }).not.toThrow();
  });
});

describe('initials', () => {
  it('takes first and last word, else the first two letters', () => {
    expect(initials('Tina Beck')).toBe('TB');
    expect(initials('anna maria  lopez')).toBe('AL');
    expect(initials('admin')).toBe('AD');
    expect(initials('x')).toBe('X');
  });

  it('is empty for a blank name and keeps composed characters whole', () => {
    expect(initials('   ')).toBe('');
    expect(initials('Émile Zola')).toBe('ÉZ');
    expect(initials('👩🏽‍🚀 Ada')).toBe('👩🏽‍🚀A');
  });
});
