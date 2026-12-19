/** Laufzeit-Konfiguration aus dem JSON-Datenblock in index.html (ARCHITECTURE §8). */
export interface RuntimeConfig {
  /** Pfad-Präfix ohne abschließenden Schrägstrich, z. B. "" oder "/snugshelf". */
  readonly baseUrl: string;
}

export const configElementId = 'snugshelf-config';

const fallback: RuntimeConfig = { baseUrl: '' };

/** Bringt einen Präfix in die Form "" oder "/a/b": führender Schrägstrich, keiner am Ende. */
export function normalizeBaseUrl(value: unknown): string {
  if (typeof value !== 'string') return '';
  const trimmed = value.trim().replace(/\/+$/, '');
  if (trimmed === '') return '';
  // Nur Pfade, keine Origins: ein Präfix wie "//evil.example" darf nie zur Host-Angabe werden.
  if (/^[a-z][a-z0-9+.-]*:/i.test(trimmed) || trimmed.startsWith('//')) return '';
  return trimmed.startsWith('/') ? trimmed : `/${trimmed}`;
}

/** Liest den Block; fehlt er oder ist er kaputt, gilt kein Präfix. */
export function readRuntimeConfig(doc: Document = document): RuntimeConfig {
  const element = doc.getElementById(configElementId);
  if (element?.textContent == null) return fallback;
  try {
    const parsed: unknown = JSON.parse(element.textContent);
    if (typeof parsed !== 'object' || parsed === null) return fallback;
    return { baseUrl: normalizeBaseUrl((parsed as Record<string, unknown>).baseUrl) };
  } catch {
    return fallback;
  }
}
