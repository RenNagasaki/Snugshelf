/**
 * Query-Schlüssel des Bereichs `cleanup`, nur über dieses Objekt. Alle beginnen mit `cleanup`. Listen der Läufe unter
 * `['cleanup','runs', …]`, ein Lauf unter `['cleanup','run', id]` (das Präfix der Listen trifft ihn nicht), Kandidaten
 * mit Filter immer unter `['cleanup','candidates', …]`, damit Events alle Abfragen über das Präfix treffen.
 */
export const cleanupKeys = {
  all: ['cleanup'] as const,
  rules: ['cleanup', 'rules'] as const,
  rule: (id: string) => ['cleanup', 'rule', id] as const,
  templates: ['cleanup', 'templates'] as const,
  vocabulary: ['cleanup', 'vocabulary'] as const,
  preview: (id: string, draft: string | null) => ['cleanup', 'preview', id, draft ?? 'stored'] as const,
  runsPrefix: ['cleanup', 'runs'] as const,
  runs: (ruleId?: string, limit?: number) => ['cleanup', 'runs', ruleId ?? 'all', limit ?? 'default'] as const,
  run: (id: string) => ['cleanup', 'run', id] as const,
  candidatesPrefix: ['cleanup', 'candidates'] as const,
  candidates: (filter: object) => ['cleanup', 'candidates', filter] as const,
  keeps: (itemId?: string) => ['cleanup', 'keeps', 'all', itemId ?? 'all'] as const,
  myKeeps: ['cleanup', 'keeps', 'me'] as const,
  trash: (includeDone: boolean) => ['cleanup', 'trash', includeDone] as const,
};
