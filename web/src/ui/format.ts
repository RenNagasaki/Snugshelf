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

// SI-Zeichen statt Intl-Einheiten: Intl schreibt im Englischen „Mb/s“, das liest sich wie Megabyte.
const byteUnits = ['B', 'kB', 'MB', 'GB', 'TB'] as const;
const bitRateUnits = ['bit/s', 'kbit/s', 'Mbit/s', 'Gbit/s'] as const;

function scaled(value: number, units: readonly string[], locale: string): string {
  let index = 0;
  let scaledValue = Math.max(0, value);
  while (scaledValue >= 1000 && index < units.length - 1) {
    scaledValue /= 1000;
    index++;
  }
  const digits = scaledValue < 10 && index > 0 ? 1 : 0;
  return `${new Intl.NumberFormat(locale, { maximumFractionDigits: digits }).format(scaledValue)} ${units[index] ?? ''}`;
}

/** Bytes in der passenden dezimalen Einheit (B, kB, MB, GB, TB), unter 10 mit einer Nachkommastelle. */
export function formatBytes(bytes: number | string, locale: string): string {
  return scaled(Number(bytes), byteUnits, locale);
}

/** Bytes je Sekunde als Bitrate (bit/s bis Gbit/s, dezimal), wie Netz-Anzeigen sie nennen. */
export function formatBitRate(bytesPerSecond: number | string, locale: string): string {
  return scaled(Number(bytesPerSecond) * 8, bitRateUnits, locale);
}

/** Prozent mit höchstens einer Nachkommastelle (`12,5 %`). */
export function formatPercent(percent: number | string, locale: string): string {
  return new Intl.NumberFormat(locale, { style: 'percent', maximumFractionDigits: 1 }).format(Number(percent) / 100);
}

/** Kleinste „runde“ Obergrenze (1, 2, 5 × 10ⁿ) ab `value`, mindestens `floor`, für die y-Achse eines Diagramms. */
export function niceMax(value: number, floor: number): number {
  const target = Math.max(value, floor);
  if (!(target > 0)) return 1;
  const magnitude = 10 ** Math.floor(Math.log10(target));
  for (const step of [1, 2, 5, 10]) {
    if (step * magnitude >= target) return step * magnitude;
  }
  return 10 * magnitude;
}

/** Kalendertag ohne Uhrzeit (`2026-11-28`, z. B. Geburtstag) in der Sprache der Oberfläche, unabhängig von der Zeitzone. */
export function formatCalendarDay(value: string, locale: string): string {
  return new Date(`${value}T00:00:00Z`).toLocaleDateString(locale, { timeZone: 'UTC', day: 'numeric', month: 'long', year: 'numeric' });
}

/** Volle Jahre zwischen zwei Kalendertagen (`yyyy-mm-dd`), z. B. das Alter am Todestag oder heute. */
export function yearsBetween(from: string, to: string): number {
  const [fy, fm, fd] = from.split('-').map(Number);
  const [ty, tm, td] = to.split('-').map(Number);
  if (fy === undefined || fm === undefined || fd === undefined || ty === undefined || tm === undefined || td === undefined) return 0;
  return ty - fy - (tm < fm || (tm === fm && td < fd) ? 1 : 0);
}
