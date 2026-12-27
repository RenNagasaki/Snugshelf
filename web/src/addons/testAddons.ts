import type { components } from '../api/schema.gen';

// Schema types, not ./model: the e2e project (no JSX) imports this file.
type AddonView = components['schemas']['AddonView'];
type AddonListView = components['schemas']['AddonListView'];

/** A loaded, signed addon `org.example.books`; tests override what they look at. */
export function addonView(over: Partial<AddonView> = {}): AddonView {
  return {
    id: 'org.example.books',
    version: '1.4.0',
    status: 'loaded',
    reason: null,
    enabled: true,
    restartPending: false,
    names: { en: 'Books', de: 'Bücher' },
    publisher: 'Example Publisher',
    license: 'MIT',
    source: 'https://example.org/books',
    contributes: { libraryTypes: ['books'], metadataProviders: ['bookdb'], jobs: [] },
    contract: '>=1.4 <2',
    cspSources: [],
    engines: [],
    meters: [],
    trust: 'signed',
    keyFingerprint: 'ab12cd34',
    pendingVersion: null,
    pendingTrust: null,
    pendingAwaitingConfirmation: false,
    removePending: false,
    firstParty: false,
    update: null,
    ...over,
  };
}

export function addonList(addons: AddonView[], over: Partial<Omit<AddonListView, 'addons'>> = {}): AddonListView {
  return { restartAllowed: false, restartPending: false, addons, ...over };
}
