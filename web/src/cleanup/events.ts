import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useServerEvent } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { ItemEventTypes } from '../ui/items';
import { cleanupKeys } from './keys';
import { terminalRunStates, type CleanupRuleView, type CleanupRunView } from './model';

/** Client-Events des Bereichs (stehen nicht in OpenAPI, Quelle `Core/Events/CleanupEvents.cs`). */
export const CleanupEventTypes = { run: 'cleanup-run', candidate: ItemEventTypes.cleanupCandidate } as const;

/** `cleanup-run` (nur Admins): ohne `matched`, `dryRun`, `trigger`, `startedAt`, `finishedAt`. */
export interface CleanupRunEvent {
  readonly runId: string;
  readonly ruleId: string | null;
  readonly state: CleanupRunView['state'];
  readonly pausedReason: CleanupRunView['pausedReason'];
  readonly items: number;
  readonly bytes: number;
}

/** `cleanup-candidate`: Zustand eines Kandidaten an einem Item (`deleteAt` nur bei aktiven). */
export interface CleanupCandidateEvent {
  readonly itemId: string;
  readonly libraryId: string;
  readonly state: string;
  readonly deleteAt: string | null;
}

function parse(data: string): Record<string, unknown> | null {
  try {
    const value: unknown = JSON.parse(data);
    return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

export function parseRunEvent(data: string): CleanupRunEvent | null {
  const d = parse(data);
  if (d === null || typeof d.runId !== 'string' || typeof d.state !== 'string') return null;
  return {
    runId: d.runId,
    ruleId: typeof d.ruleId === 'string' ? d.ruleId : null,
    state: d.state as CleanupRunEvent['state'],
    pausedReason: (typeof d.pausedReason === 'string' ? d.pausedReason : null) as CleanupRunEvent['pausedReason'],
    items: typeof d.items === 'number' ? d.items : 0,
    bytes: typeof d.bytes === 'number' ? d.bytes : 0,
  };
}

const merge = (run: CleanupRunView, event: CleanupRunEvent): CleanupRunView => ({
  ...run,
  state: event.state,
  pausedReason: event.pausedReason,
  items: event.items,
  bytes: event.bytes,
});

/**
 * Sortiert ein `cleanup-run` in Listen, Detail und `lastRun` der Regel-Liste ein, ohne Netz. Unbekannter Lauf → die Liste lädt neu (ein neuer Lauf
 * hat Felder, die das Event nicht trägt). Ein Endzustand verwirft Listen, Detail und Kandidaten (Dauer, neue Kandidaten).
 */
export function applyRunEvent(client: QueryClient, event: CleanupRunEvent): void {
  for (const [key, data] of client.getQueriesData<CleanupRunView[]>({ queryKey: cleanupKeys.runsPrefix })) {
    if (!Array.isArray(data)) continue;
    if (data.some((r) => r.id === event.runId)) client.setQueryData<CleanupRunView[]>(key, data.map((r) => (r.id === event.runId ? merge(r, event) : r)));
    else void client.invalidateQueries({ queryKey: key, exact: true });
  }
  client.setQueryData<CleanupRunView>(cleanupKeys.run(event.runId), (run) => (run === undefined ? run : merge(run, event)));
  const rules = client.getQueryData<CleanupRuleView[]>(cleanupKeys.rules);
  if (event.ruleId !== null && Array.isArray(rules) && rules.some((r) => r.id === event.ruleId)) {
    if (rules.some((r) => r.lastRun?.id === event.runId))
      client.setQueryData<CleanupRuleView[]>(cleanupKeys.rules, rules.map((r) => (r.lastRun?.id === event.runId ? { ...r, lastRun: merge(r.lastRun, event) } : r)));
    else void client.invalidateQueries({ queryKey: cleanupKeys.rules, exact: true });
  }
  if (terminalRunStates.has(event.state)) {
    void client.invalidateQueries({ queryKey: cleanupKeys.runsPrefix });
    void client.invalidateQueries({ queryKey: cleanupKeys.run(event.runId) });
    void client.invalidateQueries({ queryKey: cleanupKeys.candidatesPrefix });
  }
}

/**
 * Kandidaten-Abfragen verwerfen (alle unter dem Präfix, auch ohne Filter): bei `cleanup-candidate` und bei
 * `library-changed` (D107 (2): ab mehr als 50 Items einer Bibliothek kommt nur dieses).
 */
export function applyCandidateEvent(client: QueryClient): void {
  void client.invalidateQueries({ queryKey: cleanupKeys.candidatesPrefix });
}

/** Bindet die Event-Pflege der Admin-Seiten (einmal im Layout von `/admin/cleanup/*`). */
export function useCleanupEvents(): void {
  const client = useQueryClient();
  useServerEvent(
    CleanupEventTypes.run,
    useCallback(
      (event: ServerEvent) => {
        const run = parseRunEvent(event.data);
        if (run !== null) applyRunEvent(client, run);
      },
      [client],
    ),
  );
  const candidates = useCallback(() => {
    applyCandidateEvent(client);
  }, [client]);
  useServerEvent(CleanupEventTypes.candidate, candidates);
  useServerEvent(ItemEventTypes.libraryChanged, candidates);
}
