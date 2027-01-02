import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';

const selfImportTypesKey = ['self-import', 'types'] as const;

export interface SelfImportAvailability {
  /** `undefined` until the server has answered once. */
  readonly available: boolean | undefined;
  readonly error: Error | null;
}

/** Whether a self-import type is offered now: its addon can be switched off at any time (`addons-changed`). */
export function useSelfImport(type: string): SelfImportAvailability {
  const { api } = useServices();
  const queries = useQueryClient();
  const types = useQuery({
    queryKey: selfImportTypesKey,
    staleTime: 0,
    queryFn: async () => unwrap(await api.GET('/api/v1/self-import/types')),
  });
  useServerEvent(
    'addons-changed',
    useCallback(() => void queries.invalidateQueries({ queryKey: selfImportTypesKey }), [queries]),
  );
  return { available: types.data?.some((t) => t.type === type), error: types.error };
}
