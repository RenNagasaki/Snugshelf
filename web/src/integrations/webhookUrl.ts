import { useServices } from '../app/context';

/**
 * Absolute URL of `POST /api/v1/hooks/arr/{id}` for the *arr webhook connection. `baseUrl` is the path prefix of the
 * API client ("" or "/a/b", see `runtimeConfig`), `origin` the page's origin without a trailing slash.
 */
export function webhookUrl(origin: string, baseUrl: string, id: string): string {
  return `${origin}${baseUrl}/api/v1/hooks/arr/${encodeURIComponent(id)}`;
}

export function useWebhookUrl(id: string): string {
  const { baseUrl } = useServices();
  return webhookUrl(window.location.origin, baseUrl, id);
}
