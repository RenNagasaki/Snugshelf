import { describe, expect, it } from 'vitest';
import { webhookUrl } from './webhookUrl';

describe('webhookUrl', () => {
  it('builds the URL at the origin without a path prefix', () => {
    expect(webhookUrl('https://media.example.org', '', '0b6f5d1e-3c2a-4c55-9a51-7d2e8f1a9b3c')).toBe(
      'https://media.example.org/api/v1/hooks/arr/0b6f5d1e-3c2a-4c55-9a51-7d2e8f1a9b3c',
    );
  });

  it('keeps the path prefix of Http:BaseUrl between origin and API path', () => {
    expect(webhookUrl('http://192.0.2.10:8420', '/media/snugshelf', 'id-1')).toBe('http://192.0.2.10:8420/media/snugshelf/api/v1/hooks/arr/id-1');
  });
});
