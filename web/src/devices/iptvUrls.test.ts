import { describe, expect, it } from 'vitest';
import { iptvUrls } from './iptvUrls';

describe('iptvUrls', () => {
  it('builds both URLs at the origin without a path prefix', () => {
    expect(iptvUrls('https://media.example.org', '', 'snk1_abc')).toEqual({
      playlist: 'https://media.example.org/api/v1/iptv/channels.m3u?api_key=snk1_abc',
      guide: 'https://media.example.org/api/v1/iptv/guide.xml?api_key=snk1_abc',
    });
  });

  it('keeps the path prefix of Http:BaseUrl between origin and API path', () => {
    expect(iptvUrls('https://example.org:8443', '/media/snugshelf', 'snk1_abc')).toEqual({
      playlist: 'https://example.org:8443/media/snugshelf/api/v1/iptv/channels.m3u?api_key=snk1_abc',
      guide: 'https://example.org:8443/media/snugshelf/api/v1/iptv/guide.xml?api_key=snk1_abc',
    });
  });

  it('percent-encodes characters of the key that would break the query', () => {
    expect(iptvUrls('http://192.0.2.10', '', 'a+b/c=d&e f').playlist).toBe('http://192.0.2.10/api/v1/iptv/channels.m3u?api_key=a%2Bb%2Fc%3Dd%26e%20f');
  });
});
