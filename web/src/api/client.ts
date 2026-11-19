import { ApiError, toProblem } from './problem';
import createClient, { type Client } from 'openapi-fetch';
import type { components, paths } from './schema.gen';

/** Typisierter Client für /api/v1. Die Typen erzeugt openapi-typescript aus docs/api/openapi.json (`npm run api:generate`). */
export type ApiClient = Client<paths>;

export type SystemInfo = components['schemas']['SystemInfoResponse'];
export type UserView = components['schemas']['UserView'];
export type AdminNotice = components['schemas']['AdminNoticeView'];
export type InvitationCreated = components['schemas']['InvitationCreated'];
export type ResetCodeCreated = components['schemas']['ResetCodeCreated'];
export type ThirdPartyLicenses = components['schemas']['ThirdPartyLicensesResponse'];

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

/** Ergebnis von openapi-fetch: data bei Erfolg, sonst ApiError mit dem code der Antwort. */
export function unwrap<T>(result: { data?: T; error?: unknown; response: Response }): T {
  if (result.error !== undefined || !result.response.ok) {
    throw new ApiError(toProblem(result.response.status, result.error));
  }
  return result.data as T;
}
