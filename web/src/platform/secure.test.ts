import { afterEach, describe, expect, it, vi } from 'vitest';
import { copyText, hasLocks, randomId, withLock } from './secure';

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('ohne Secure Context', () => {
  it('liefert eine gültige UUID v4 über getRandomValues', () => {
    vi.stubGlobal('isSecureContext', false);
    const id = randomId();
    expect(id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(randomId()).not.toBe(id);
  });

  it('führt withLock unserialisiert aus', async () => {
    vi.stubGlobal('isSecureContext', false);
    expect(hasLocks()).toBe(false);
    await expect(withLock('refresh', () => Promise.resolve(7))).resolves.toBe(7);
  });

  it('meldet, dass Kopieren nicht geht', async () => {
    vi.stubGlobal('isSecureContext', false);
    await expect(copyText('abc')).resolves.toBe(false);
  });
});
