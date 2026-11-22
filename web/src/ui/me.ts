import { useQuery } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';

/** Eigener User (`GET /users/me`), geteilt von Konto und Startseite. */
export function useMe() {
  const { api } = useServices();
  return useQuery({ queryKey: ['users', 'me'], queryFn: async () => unwrap(await api.GET('/api/v1/users/me')) });
}
