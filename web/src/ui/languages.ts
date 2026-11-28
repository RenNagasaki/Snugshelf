/** Sprachen der Metadaten (D120) zur Auswahl: Tags, die TMDB kennt. Ein gespeicherter Wert außerhalb der Liste bleibt wählbar. */
export const metadataLanguages = [
  'en-US', 'de-DE', 'fr-FR', 'es-ES', 'it-IT', 'nl-NL', 'pt-BR', 'pt-PT', 'sv-SE', 'da-DK', 'no-NO', 'fi-FI', 'pl-PL', 'cs-CZ',
  'hu-HU', 'tr-TR', 'ru-RU', 'uk-UA', 'ja-JP', 'ko-KR', 'zh-CN', 'zh-TW',
] as const;

export const defaultMetadataLanguage = 'en-US';

/** Liste samt `current`, falls der gespeicherte Wert nicht darin steht (leer = keiner). */
export function languageOptions(current: string): readonly string[] {
  return current === '' || (metadataLanguages as readonly string[]).includes(current) ? metadataLanguages : [current, ...metadataLanguages];
}

/** Name der Sprache in der Sprache der Oberfläche, dahinter der Tag: „Deutsch (Deutschland) (de-DE)“. */
export function languageName(tag: string, uiLanguage: string): string {
  try {
    const name = new Intl.DisplayNames([uiLanguage], { type: 'language' }).of(tag);
    return name === undefined || name === tag ? tag : `${name} (${tag})`;
  } catch {
    return tag;
  }
}
