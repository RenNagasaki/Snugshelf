/**
 * Dauerhafter Speicher der Anmeldung (ARCHITECTURE §7): Refresh-Token und deviceId liegen in IndexedDB, das
 * Access-Token nie (nur im Speicher). IndexedDB gibt es auch ohne Secure Context (D36), alle Tabs eines
 * Browsers sehen denselben Stand.
 */
export interface KeyValueStore {
  get(key: StoreKey): Promise<string | undefined>;
  set(key: StoreKey, value: string): Promise<void>;
  delete(key: StoreKey): Promise<void>;
}

export type StoreKey = 'refreshToken' | 'deviceId';

const dbName = 'snugshelf';
const storeName = 'auth';

function request<T>(req: IDBRequest<T>): Promise<T> {
  return new Promise((resolve, reject) => {
    req.onsuccess = () => {
      resolve(req.result);
    };
    req.onerror = () => {
      reject(req.error ?? new Error('IndexedDB request failed'));
    };
  });
}

export class IndexedDbStore implements KeyValueStore {
  private db: Promise<IDBDatabase> | undefined;

  constructor(private readonly factory: IDBFactory = indexedDB) {}

  private open(): Promise<IDBDatabase> {
    this.db ??= new Promise((resolve, reject) => {
      const req = this.factory.open(dbName, 1);
      req.onupgradeneeded = () => {
        req.result.createObjectStore(storeName);
      };
      req.onsuccess = () => {
        resolve(req.result);
      };
      req.onerror = () => {
        reject(req.error ?? new Error('IndexedDB open failed'));
      };
    });
    return this.db;
  }

  private async store(mode: IDBTransactionMode): Promise<IDBObjectStore> {
    const db = await this.open();
    return db.transaction(storeName, mode).objectStore(storeName);
  }

  async get(key: StoreKey): Promise<string | undefined> {
    const value: unknown = await request((await this.store('readonly')).get(key));
    return typeof value === 'string' ? value : undefined;
  }

  async set(key: StoreKey, value: string): Promise<void> {
    await request((await this.store('readwrite')).put(value, key));
  }

  async delete(key: StoreKey): Promise<void> {
    await request((await this.store('readwrite')).delete(key));
  }
}

/** Für Tests und als Rückfall, wenn IndexedDB fehlt (z. B. manche private Fenster): gilt nur für diesen Tab. */
export class MemoryStore implements KeyValueStore {
  private readonly values = new Map<StoreKey, string>();

  get(key: StoreKey): Promise<string | undefined> {
    return Promise.resolve(this.values.get(key));
  }

  set(key: StoreKey, value: string): Promise<void> {
    this.values.set(key, value);
    return Promise.resolve();
  }

  delete(key: StoreKey): Promise<void> {
    this.values.delete(key);
    return Promise.resolve();
  }
}
