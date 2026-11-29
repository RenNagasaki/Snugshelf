import { queryOptions, useQuery } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import { useServices } from '../app/context';

/**
 * Alle Benutzer (Verwaltung: Benutzer, Bibliotheken, Lösch-Regeln, Import). Lädt bei jedem Öffnen einer Seite neu
 * (`staleTime: 0` gegen den Standard 30 s, D128): Benutzer entstehen auch ohne diese Oberfläche, etwa beim Einlösen
 * einer Einladung, und dafür gibt es kein Server-Event, das den Cache verwirft.
 */
export function usersQuery(api: ApiClient) {
  return queryOptions({ queryKey: ['users'], queryFn: async () => unwrap(await api.GET('/api/v1/users')), staleTime: 0 });
}

export function useUsers() {
  const { api } = useServices();
  return useQuery(usersQuery(api));
}
