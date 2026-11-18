import createClient, { type Client } from 'openapi-fetch';
import type { components, paths } from './schema.gen';

/** Typisierter Client für /api/v1. Die Typen erzeugt openapi-typescript aus docs/api/openapi.json (`npm run api:generate`). */
export type ApiClient = Client<paths>;

export type SystemInfo = components['schemas']['SystemInfoResponse'];

export interface ApiClientOptions {
  /** Pfad-Präfix aus Http:BaseUrl ("" oder "/a/b", siehe runtimeConfig), oder eine Origin in Tests. */
  readonly baseUrl: string;
  readonly fetch?: (input: Request) => Promise<Response>;
}

export function createApiClient(options: ApiClientOptions): ApiClient {
  return createClient<paths>({
    baseUrl: options.baseUrl,
    ...(options.fetch === undefined ? {} : { fetch: options.fetch }),
  });
}
