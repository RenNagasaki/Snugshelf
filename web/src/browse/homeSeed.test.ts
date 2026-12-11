import { QueryClient } from '@tanstack/react-query';
import { afterEach, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { itemKeys } from '../ui/items';
import { homeSeed, redrawHomeSeed, resetHomeSeed, setHomeSeedSource } from './homeSeed';
import { homeQuery } from './queries';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

afterEach(() => {
  resetHomeSeed();
});

describe('homeSeed', () => {
  it('draws once and keeps the value until reset', () => {
    const draws = [17, -5];
    setHomeSeedSource(() => draws.shift() ?? 0);
    expect(homeSeed()).toBe(17);
    expect(homeSeed()).toBe(17);
    expect(draws).toEqual([-5]);
    setHomeSeedSource(() => -5);
    expect(homeSeed()).toBe(-5);
  });

  it('redraws from the same source and keeps the new value', () => {
    const draws = [17, 42, 99];
    setHomeSeedSource(() => draws.shift() ?? 0);
    expect(homeSeed()).toBe(17);
    expect(redrawHomeSeed()).toBe(42);
    expect(homeSeed()).toBe(42);
    expect(draws).toEqual([99]);
  });

  it('draws an int32 from crypto by default', () => {
    resetHomeSeed();
    const seed = homeSeed();
    expect(Number.isInteger(seed)).toBe(true);
    expect(seed).toBeGreaterThanOrEqual(-(2 ** 31));
    expect(seed).toBeLessThan(2 ** 31);
    expect(homeSeed()).toBe(seed);
  });

  it('is sent with every GET /home, also after an item event invalidated it', async () => {
    let draws = 0;
    setHomeSeedSource(() => {
      draws += 1;
      return -123456;
    });
    const seen: (string | null)[] = [];
    const fetch = (request: Request) => {
      const url = new URL(request.url);
      if (url.pathname === '/api/v1/home') seen.push(url.searchParams.get('seed'));
      return Promise.resolve(json({ hubs: [] }));
    };
    const api = createApiClient({ baseUrl: 'http://test', fetch });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    await client.query(homeQuery(api));
    await client.invalidateQueries({ queryKey: itemKeys.home() });
    await client.refetchQueries({ queryKey: itemKeys.home() });
    expect(homeQuery(api).queryKey).toEqual(itemKeys.home());
    expect(seen).toEqual(['-123456', '-123456']);
    expect(draws).toBe(1);
  });
});
