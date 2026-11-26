import { graphemes } from '../ui/format';
import { normalizeAppearance, serverNameMaxLength, type AppearanceInput } from '../ui/appearance';

/** Dateiformat „Design teilen“ (D116): nur die Schlüssel, damit ein Design zwischen Servern wandern kann. */
export const shareFormat = 'snugshelf-appearance';
export const shareVersion = 1;

export function exportAppearance(view: AppearanceInput): string {
  const value = normalizeAppearance(view);
  return `${JSON.stringify({ format: shareFormat, version: shareVersion, ...value }, null, 2)}\n`;
}

/** Höchstens `max` UTF-16-Einheiten wie der Server (`string.Length`), ohne ein Zeichen zu zerteilen. */
function cut(text: string, max: number): string {
  let out = '';
  for (const g of graphemes(text)) {
    if (out.length + g.length > max) break;
    out += g;
  }
  return out;
}

export type ImportResult = { readonly ok: true; readonly value: AppearanceInput } | { readonly ok: false };

/**
 * Liest eine exportierte Datei. Fremdes Format, neuere Version oder kaputtes JSON → abgelehnt. Unbekannte Schlüssel
 * einzelner Werte fallen auf den Standard zurück (wie bei einem neueren Server), ein zu langer Name wird gekürzt.
 */
export function importAppearance(text: string): ImportResult {
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    return { ok: false };
  }
  if (typeof parsed !== 'object' || parsed === null) return { ok: false };
  const record = parsed as Record<string, unknown>;
  if (record.format !== shareFormat || typeof record.version !== 'number' || record.version > shareVersion) return { ok: false };
  const value = normalizeAppearance(record);
  const name = value.serverName === null ? null : cut(value.serverName, serverNameMaxLength);
  return { ok: true, value: { ...value, serverName: name } };
}

export function sameAppearance(a: AppearanceInput, b: AppearanceInput): boolean {
  const x = normalizeAppearance(a);
  const y = normalizeAppearance(b);
  return (
    x.accent === y.accent &&
    x.mode === y.mode &&
    x.corners === y.corners &&
    x.headings === y.headings &&
    x.serverName === y.serverName &&
    x.homeHero === y.homeHero
  );
}
