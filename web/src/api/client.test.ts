import { describe, expect, it } from 'vitest';
import { createApiClient, type SystemInfo } from './client';

describe('createApiClient', () => {
  it('ruft system/info unter dem Präfix ab', async () => {
    const info: SystemInfo = {
      version: '0.1.0',
      minClientVersion: '0.1.0',
      license: 'AGPL-3.0-only',
      sourceUrl: 'https://example.invalid/snugshelf',
      setupRequired: false,
      stallSeconds: 10,
    };
    const seen: string[] = [];
    const client = createApiClient({
      baseUrl: 'http://server.test/snugshelf',
      fetch: (request) => {
        seen.push(request.url);
        return Promise.resolve(Response.json(info));
      },
    });

    const { data, error } = await client.GET('/api/v1/system/info');

    expect(error).toBeUndefined();
    expect(data).toEqual(info);
    expect(seen).toEqual(['http://server.test/snugshelf/api/v1/system/info']);
  });
});
