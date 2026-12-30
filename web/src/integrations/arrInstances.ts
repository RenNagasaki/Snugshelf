import { queryOptions, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import { isAddonOff } from '../api/problem';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';

export type ArrKind = NonNullable<components['schemas']['ArrKind']>;
export type ArrInstanceView = components['schemas']['ArrInstanceView'];
export type ArrInstanceInput = components['schemas']['ArrInstanceInput'];
export type ArrTestResult = components['schemas']['ArrTestResult'];

/** Values of `ArrKind` (Integrations); the API has no list of them. */
export const arrKinds: readonly ArrKind[] = ['sonarr', 'radarr'];

/** Like `ArrInstanceService.MaxPathMappings`. */
export const maxPathMappings = 50;

export const arrInstancesKey = ['integrations', 'arr'] as const;

/** Target warnings follow library folders that other pages change, so this list is never fresh. */
export function arrInstancesQuery(api: ApiClient) {
  return queryOptions({
    queryKey: arrInstancesKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/integrations/arr')),
    staleTime: 0,
  });
}

export function useArrInstances() {
  const { api } = useServices();
  return useQuery(arrInstancesQuery(api));
}

/** `onError` of a write: a refusal because the addon is off reloads the list, which then says so. */
export function useReloadWhenArrOff(): (error: unknown) => void {
  const queries = useQueryClient();
  return (error) => {
    if (isAddonOff(error)) void queries.invalidateQueries({ queryKey: arrInstancesKey });
  };
}

export interface MappingRow {
  readonly key: number;
  readonly from: string;
  readonly to: string;
}

export interface ArrDraft {
  readonly kind: ArrKind;
  readonly name: string;
  readonly baseUrl: string;
  readonly apiKey: string;
  readonly mappings: readonly MappingRow[];
  readonly removeEntryAfterDelete: boolean;
}

let nextRowKey = 0;

export function mappingRow(from = '', to = ''): MappingRow {
  nextRowKey += 1;
  return { key: nextRowKey, from, to };
}

export function draftFrom(instance: ArrInstanceView | undefined): ArrDraft {
  return {
    kind: instance?.kind ?? 'sonarr',
    name: instance?.name ?? '',
    baseUrl: instance?.baseUrl ?? '',
    apiKey: '',
    mappings: instance?.pathMappings.map((m) => mappingRow(m.from, m.to)) ?? [],
    removeEntryAfterDelete: instance?.removeEntryAfterDelete ?? false,
  };
}

/** Same comparison as `LocalPaths.TrimEnd` on the server: trimmed, trailing separators off, a lone `/` stays. */
export function normalizeArrPath(path: string): string {
  let trimmed = path.trim();
  const minimum = trimmed.startsWith('/') ? 1 : 0;
  while (trimmed.length > minimum && (trimmed.endsWith('/') || trimmed.endsWith('\\'))) trimmed = trimmed.slice(0, -1);
  return trimmed;
}

const isEmptyRow = (row: MappingRow) => row.from.trim() === '' && row.to.trim() === '';

/** Keys of the rows whose *arr path an earlier row already maps. */
export function duplicateRows(rows: readonly MappingRow[]): ReadonlySet<number> {
  const seen = new Set<string>();
  const duplicates = new Set<number>();
  for (const row of rows) {
    const from = normalizeArrPath(row.from);
    if (from === '') continue;
    if (seen.has(from)) duplicates.add(row.key);
    seen.add(from);
  }
  return duplicates;
}

/**
 * Body of `POST`/`PUT /integrations/arr`. `pathMappings` is always the complete list (`null` would clear all), `kind`
 * is fixed after creation and an empty key on edit keeps the stored one.
 */
export function toArrInput(draft: ArrDraft, editing: boolean): ArrInstanceInput {
  const apiKey = draft.apiKey.trim();
  return {
    kind: editing ? null : draft.kind,
    name: draft.name.trim(),
    baseUrl: draft.baseUrl.trim(),
    apiKey: editing && apiKey === '' ? null : apiKey,
    pathMappings: draft.mappings.filter((row) => !isEmptyRow(row)).map((row) => ({ from: row.from.trim(), to: row.to.trim() })),
    removeEntryAfterDelete: draft.removeEntryAfterDelete,
  };
}

/** Whether the draft differs from the stored instance; the key field counts only when filled. */
export function isDirty(draft: ArrDraft, instance: ArrInstanceView): boolean {
  const stored = toArrInput(draftFrom(instance), true);
  return JSON.stringify(toArrInput(draft, true)) !== JSON.stringify(stored);
}

// The generated enum allows null because LibraryView.arrKind is nullable; the server never sends an instance without a kind.
export function instanceKind(instance: Pick<ArrInstanceView, 'kind'>): ArrKind {
  if (instance.kind === null) throw new Error('arr instance without kind');
  return instance.kind;
}
