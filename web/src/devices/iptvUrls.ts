import { useServices } from '../app/context';

export interface IptvUrls {
  /** Channel list for IPTV apps (`GET /api/v1/iptv/channels.m3u`). */
  readonly playlist: string;
  /** XMLTV guide (`GET /api/v1/iptv/guide.xml`). */
  readonly guide: string;
}

/**
 * Absolute IPTV URLs with the key in `api_key` (IPTV apps cannot send headers). `baseUrl` is the path prefix the API
 * client uses ("" or "/a/b", see `runtimeConfig`), `origin` the page's origin without a trailing slash.
 */
export function iptvUrls(origin: string, baseUrl: string, key: string): IptvUrls {
  const api = `${origin}${baseUrl}/api/v1/iptv`;
  const query = `?api_key=${encodeURIComponent(key)}`;
  return { playlist: `${api}/channels.m3u${query}`, guide: `${api}/guide.xml${query}` };
}

export function useIptvUrls(key: string): IptvUrls {
  const { baseUrl } = useServices();
  return iptvUrls(window.location.origin, baseUrl, key);
}
