import { useQuery } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';

/** `GET /system/info` (u. a. `setupRequired`, `stallSeconds` für den Player), eine Abfrage für alle Bereiche (M3 Welle 0d). */
export function useSystemInfo() {
  const { api } = useServices();
  return useQuery({ queryKey: ['system', 'info'], queryFn: async () => unwrap(await api.GET('/api/v1/system/info')) });
}
