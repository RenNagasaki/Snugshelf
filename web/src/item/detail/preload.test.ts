import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it } from 'vitest';
import { createApiClient } from '../../api/client';
import { itemKeys } from '../../ui/items';
import { preloadItem } from './preload';

const items: Record<string, unknown> = {
  '/api/v1/items/show': { id: 'show', kind: 'show' },
  '/api/v1/items/show/children': [{ id: 's1' }, { id: 's2' }],
  '/api/v1/items/s1/children': [{ id: 'e1' }],
  '/api/v1/items/s2/children': [{ id: 'e2' }],
  '/api/v1/items/s2': { id: 's2', kind: 'season' },
  '/api/v1/items/movie': { id: 'movie', kind: 'movie' },
};

function setup() {
  const requested: string[] = [];
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    requested.push(path);
    const body = items[path];
    return Promise.resolve(
      body === undefined ? new Response(null, { status: 404 }) : new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } }),
    );
  };
  return { client: new QueryClient(), api: createApiClient({ baseUrl: 'http://test', fetch }), requested };
}

describe('preloadItem (D128 Stufe 2)', () => {
  it('Serie: Detail, Staffeln und die Episoden der ersten Staffel', async () => {
    const { client, api, requested } = setup();
    await preloadItem(client, api, 'show');
    expect(client.getQueryData(itemKeys.children('s1'))).toEqual([{ id: 'e1' }]);
    expect(requested).toEqual(['/api/v1/items/show', '/api/v1/items/show/children', '/api/v1/items/s1/children']);
  });

  it('Staffel: Detail und ihre Episoden', async () => {
    const { client, api, requested } = setup();
    await preloadItem(client, api, 's2');
    expect(client.getQueryData(itemKeys.children('s2'))).toEqual([{ id: 'e2' }]);
    expect(requested).toEqual(['/api/v1/items/s2', '/api/v1/items/s2/children']);
  });

  it('Film: nur das Detail', async () => {
    const { client, api, requested } = setup();
    await preloadItem(client, api, 'movie');
    expect(client.getQueryData(itemKeys.detail('movie'))).toEqual({ id: 'movie', kind: 'movie' });
    expect(requested).toEqual(['/api/v1/items/movie']);
  });
});
