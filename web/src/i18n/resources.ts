/**
 * Texte je Bereich (ROADMAP › „Paralleles Arbeiten“): `locales/<sprache>/<bereich>.json`, ein Plan schreibt nur
 * in die Dateien seines Bereichs. Alle Dateien einer Sprache werden tief zu einer Ressource zusammengeführt
 * (`errors.<gruppe>` aus mehreren Dateien). Ein neuer Bereich braucht keine Änderung hier.
 */
export type Messages = { readonly [key: string]: string | Messages };

const files = import.meta.glob<Messages>('./locales/*/*.json', { eager: true, import: 'default' });

/** Pfad `./locales/<sprache>/<bereich>.json` → Sprache und Bereich. */
export function parseLocalePath(path: string): { language: string; area: string } {
  const match = /^\.\/locales\/([^/]+)\/([^/]+)\.json$/.exec(path);
  if (match?.[1] === undefined || match[2] === undefined) throw new Error(`Locale-Datei außerhalb des Schemas: ${path}`);
  return { language: match[1], area: match[2] };
}

/** Führt `source` tief in `target` zusammen. Ein Blatt, das schon existiert, ist ein Fehler (Schlüssel in zwei Dateien). */
export function mergeMessages(target: Record<string, string | Messages>, source: Messages, origin: string, prefix = ''): void {
  for (const [key, value] of Object.entries(source)) {
    const path = prefix ? `${prefix}.${key}` : key;
    const existing = target[key];
    if (typeof value === 'string') {
      if (existing !== undefined) throw new Error(`Schlüssel ${path} doppelt (${origin})`);
      target[key] = value;
    } else {
      if (typeof existing === 'string') throw new Error(`Schlüssel ${path} doppelt (${origin})`);
      const child: Record<string, string | Messages> = existing === undefined ? {} : { ...existing };
      mergeMessages(child, value, origin, path);
      target[key] = child;
    }
  }
}

/** Bereichsdateien je Sprache, für den Test auf gleiche Schlüssel je Datei. */
export const localeFiles: ReadonlyMap<string, ReadonlyMap<string, Messages>> = (() => {
  const byLanguage = new Map<string, Map<string, Messages>>();
  for (const [path, messages] of Object.entries(files)) {
    const { language, area } = parseLocalePath(path);
    let areas = byLanguage.get(language);
    if (areas === undefined) {
      areas = new Map();
      byLanguage.set(language, areas);
    }
    areas.set(area, messages);
  }
  return byLanguage;
})();

export function messagesFor(language: string): Messages {
  const merged: Record<string, string | Messages> = {};
  for (const [area, messages] of localeFiles.get(language) ?? []) mergeMessages(merged, messages, `${language}/${area}.json`);
  return merged;
}
