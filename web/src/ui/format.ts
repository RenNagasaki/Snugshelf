/** Datum und Uhrzeit in der Sprache der Oberfläche, `–` ohne Wert. */
export function formatDate(value: string | null | undefined, locale: string): string {
  return value == null ? '–' : new Date(value).toLocaleString(locale);
}
