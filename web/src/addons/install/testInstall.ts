import type { components } from '../../api/schema.gen';

// Schema types, not ./model: the e2e project (no JSX) imports this file.
type Schemas = components['schemas'];

export const signedFingerprint = 'a1'.repeat(32);
export const unknownFingerprint = 'b2'.repeat(32);
export const validSha256 = 'c3'.repeat(32);

/** A new, signed `org.example.books` 1.4.0 fetched from a URL; tests override what they look at. */
export function inspection(over: Partial<Schemas['AddonInspection']> = {}): Schemas['AddonInspection'] {
  return {
    token: 'tok-1',
    addonId: 'org.example.books',
    version: '1.4.0',
    names: { en: 'Books', de: 'Bücher' },
    descriptions: { en: 'Audiobooks and ebooks on the shelf.' },
    publisher: 'Example Publisher',
    license: 'MIT',
    source: 'https://example.org/books',
    contributes: { libraryTypes: ['books'], metadataProviders: ['bookdb'] },
    trust: 'signed',
    keyFingerprint: signedFingerprint,
    keyName: 'Example key',
    installedVersion: null,
    pendingVersion: null,
    kind: 'new',
    packageSource: 'url',
    sourceLabel: 'https://example.org/books-1.4.0.snugaddon',
    contentDigest: 'd4'.repeat(32),
    expiresAt: '2026-12-24T10:30:00Z',
    ...over,
  };
}

export function committed(over: Partial<Schemas['AddonCommitted']> = {}): Schemas['AddonCommitted'] {
  return { addonId: 'org.example.books', version: '1.4.0', kind: 'new', trust: 'signed', keyFingerprint: signedFingerprint, awaitingConfirmation: false, ...over };
}

export function repository(over: Partial<Schemas['AddonRepositoryView']> = {}): Schemas['AddonRepositoryView'] {
  return {
    id: 'r1',
    url: 'https://addons.example.org/index.json',
    name: 'Example addons',
    lastCheckedAt: null,
    lastError: null,
    createdAt: '2026-12-20T09:00:00Z',
    ...over,
  };
}

export function repositoryEntry(over: Partial<Schemas['AddonRepositoryEntryView']> = {}): Schemas['AddonRepositoryEntryView'] {
  return {
    id: 'org.example.feeds',
    version: '2.0.0',
    contract: '>=1.6 <2',
    minServerVersion: null,
    url: 'https://addons.example.org/feeds-2.0.0.snugaddon',
    sha256: validSha256,
    size: 1840211,
    signatureKey: 'example-2026',
    keyFingerprint: signedFingerprint,
    keyTrusted: true,
    compatible: true,
    incompatibleReason: null,
    installedVersion: null,
    pendingVersion: null,
    ...over,
  };
}

export function indexKey(over: Partial<Schemas['AddonIndexKeyView']> = {}): Schemas['AddonIndexKeyView'] {
  return { id: 'example-2026', publicKey: 'MCowBQYDK2VwAyEAexample', fingerprint: unknownFingerprint, trusted: false, ...over };
}

export function publisherKey(over: Partial<Schemas['AddonPublisherKeyView']> = {}): Schemas['AddonPublisherKeyView'] {
  return { fingerprint: signedFingerprint, publicKey: 'MCowBQYDK2VwAyEAtrusted', name: 'Example key', trustedAt: '2026-12-20T09:00:00Z', trustedByUserId: null, ...over };
}

/** A problem+json body with the localized server `detail`. */
export function refusalBody(status: number, code: string, detail: string) {
  return { status, code, title: code, detail };
}
