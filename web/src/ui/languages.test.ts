import { describe, expect, it } from 'vitest';
import { languageName, languageOptions, metadataLanguages } from './languages';

describe('languages', () => {
  it('keeps a stored language that is not in the list as first option', () => {
    expect(languageOptions('ca-ES')[0]).toBe('ca-ES');
    expect(languageOptions('ca-ES')).toHaveLength(metadataLanguages.length + 1);
  });

  it('offers the plain list for known or empty values', () => {
    expect(languageOptions('de-DE')).toBe(metadataLanguages);
    expect(languageOptions('')).toBe(metadataLanguages);
  });

  it('names a language in the interface language with its tag', () => {
    expect(languageName('de-DE', 'en')).toBe('German (Germany) (de-DE)');
    expect(languageName('de-DE', 'de')).toBe('Deutsch (Deutschland) (de-DE)');
  });

  it('falls back to the tag for values Intl rejects', () => {
    expect(languageName('not a tag', 'en')).toBe('not a tag');
  });
});
