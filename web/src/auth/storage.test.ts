import { IDBFactory } from 'fake-indexeddb';
import { describe, expect, it } from 'vitest';
import { IndexedDbStore } from './storage';

describe('IndexedDbStore', () => {
  it('teilt den Stand zwischen zwei Instanzen (zwei Tabs) und löscht einzeln', async () => {
    const factory = new IDBFactory();
    const tabA = new IndexedDbStore(factory);
    const tabB = new IndexedDbStore(factory);

    await tabA.set('refreshToken', 'r1');
    await tabA.set('deviceId', 'd1');
    expect(await tabB.get('refreshToken')).toBe('r1');

    await tabB.delete('refreshToken');
    expect(await tabA.get('refreshToken')).toBeUndefined();
    expect(await tabA.get('deviceId')).toBe('d1');
  });
});
