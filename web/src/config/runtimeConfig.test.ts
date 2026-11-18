import { describe, expect, it } from 'vitest';
import { configElementId, normalizeBaseUrl, readRuntimeConfig } from './runtimeConfig';

function docWith(json: string | null): Document {
  const doc = document.implementation.createHTMLDocument('t');
  if (json !== null) {
    const script = doc.createElement('script');
    script.type = 'application/json';
    script.id = configElementId;
    script.textContent = json;
    doc.head.appendChild(script);
  }
  return doc;
}

describe('readRuntimeConfig', () => {
  it('liest den Präfix aus dem Datenblock', () => {
    expect(readRuntimeConfig(docWith('{"baseUrl":"/snugshelf/"}'))).toEqual({ baseUrl: '/snugshelf' });
  });

  it('fällt ohne Block auf keinen Präfix zurück', () => {
    expect(readRuntimeConfig(docWith(null))).toEqual({ baseUrl: '' });
  });

  it('fällt bei kaputtem JSON auf keinen Präfix zurück', () => {
    expect(readRuntimeConfig(docWith('{baseUrl:'))).toEqual({ baseUrl: '' });
  });
});

describe('normalizeBaseUrl', () => {
  it.each([
    ['', ''],
    ['/', ''],
    ['media', '/media'],
    ['/a/b//', '/a/b'],
    ['//evil.example', ''],
    ['https://evil.example/x', ''],
    [42, ''],
  ])('%s → %s', (input, expected) => {
    expect(normalizeBaseUrl(input)).toBe(expected);
  });
});
