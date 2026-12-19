import { queryOptions, useQuery } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import { useServices } from '../app/context';

export function meQuery(api: ApiClient) {
  return queryOptions({ queryKey: ['users', 'me'], queryFn: async () => unwrap(await api.GET('/api/v1/users/me')) });
}

/** Eigener User (`GET /users/me`), geteilt von Konto und Startseite. */
export function useMe() {
  const { api } = useServices();
  return useQuery(meQuery(api));
}
