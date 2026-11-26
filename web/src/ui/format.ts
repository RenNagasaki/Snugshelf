/** Datum und Uhrzeit in der Sprache der Oberfläche, `–` ohne Wert. */
export function formatDate(value: string | null | undefined, locale: string): string {
  return value == null ? '–' : new Date(value).toLocaleString(locale);
}

/** Nur das Datum in der Sprache der Oberfläche (z. B. „wird am … gelöscht“), `–` ohne Wert. */
export function formatDay(value: string | null | undefined, locale: string): string {
  return value == null ? '–' : new Date(value).toLocaleDateString(locale);
}

/** Bytes als Gigabyte (dezimal, 1 GB = 10⁹ Bytes) mit höchstens einer Nachkommastelle. */
export function formatGigabytes(bytes: number | string, locale: string): string {
  return new Intl.NumberFormat(locale, { style: 'unit', unit: 'gigabyte', maximumFractionDigits: 1 }).format(Number(bytes) / 1e9);
}

/** 1 s = 10.000.000 Ticks (`PositionTicks` des Servers, wie .NET `TimeSpan`). */
export const ticksPerSecond = 10_000_000;

/** Anteil `positionTicks` an `runtimeSeconds` in ganzen Prozent (0 bis 100), `null` ohne Laufzeit. */
export function watchedPercent(positionTicks: number | string, runtimeSeconds: number | string | null | undefined): number | null {
  const runtime = runtimeSeconds == null ? 0 : Number(runtimeSeconds);
  if (!(runtime > 0)) return null;
  const percent = Math.round((Number(positionTicks) / (runtime * ticksPerSecond)) * 100);
  return Math.min(100, Math.max(0, percent));
}

/** Zeichen, wie Leser sie zählen (Graphem-Cluster: Emoji mit Hautton, Buchstaben mit Akzent bleiben ganz). */
export function graphemes(text: string): string[] {
  return Array.from(new Intl.Segmenter(undefined, { granularity: 'grapheme' }).segment(text), (s) => s.segment);
}
