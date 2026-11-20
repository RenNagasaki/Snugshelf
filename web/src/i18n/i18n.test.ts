import { describe, expect, it } from 'vitest';
import { pickLanguage, supportedLanguages } from './index';
import { localeFiles, mergeMessages, messagesFor, parseLocalePath, type Messages } from './resources';

function keys(value: Messages | string, prefix = ''): string[] {
  if (typeof value === 'string') return [prefix];
  return Object.entries(value).flatMap(([k, v]) => keys(v, prefix ? `${prefix}.${k}` : k));
}

describe('Übersetzungen', () => {
  it('jede Sprache hat dieselben Bereichsdateien', () => {
    expect([...localeFiles.keys()].sort()).toEqual([...supportedLanguages].sort());
    const [first, ...rest] = supportedLanguages.map((l) => [...(localeFiles.get(l)?.keys() ?? [])].sort());
    for (const areas of rest) expect(areas).toEqual(first);
  });

  it('jede Bereichsdatei hat in allen Sprachen dieselben Schlüssel', () => {
    for (const area of localeFiles.get('en')?.keys() ?? []) {
      const expected = keys(localeFiles.get('en')?.get(area) ?? {}).sort();
      for (const language of supportedLanguages) {
        expect({ area, language, keys: keys(localeFiles.get(language)?.get(area) ?? {}).sort() }).toEqual({ area, language, keys: expected });
      }
    }
  });

  it('kein Schlüssel steht in zwei Bereichsdateien, errors wird tief zusammengeführt', () => {
    for (const language of supportedLanguages) {
      const merged = messagesFor(language);
      const total = [...(localeFiles.get(language)?.values() ?? [])].reduce((n, m) => n + keys(m).length, 0);
      expect(keys(merged)).toHaveLength(total);
      expect(Object.keys(merged.errors ?? {}).length).toBeGreaterThan(1);
    }
  });

  it('ein doppelter Schlüssel ist ein Fehler', () => {
    const target = {};
    mergeMessages(target, { errors: { a: { x: '1' } } }, 'eins');
    mergeMessages(target, { errors: { a: { y: '2' } } }, 'zwei');
    expect(target).toEqual({ errors: { a: { x: '1', y: '2' } } });
    expect(() => {
      mergeMessages(target, { errors: { a: { x: '3' } } }, 'drei');
    }).toThrow(/errors\.a\.x doppelt \(drei\)/);
    expect(() => parseLocalePath('./locales/de.json')).toThrow();
  });

  it('wählt die erste unterstützte Sprache', () => {
    expect(pickLanguage(['fr-FR', 'de-AT', 'en'])).toBe('de');
    expect(pickLanguage(['fr'])).toBe('en');
  });
});
