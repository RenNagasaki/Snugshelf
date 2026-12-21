import { describe, expect, it } from 'vitest';
import type { LibraryView } from '../ui/libraries';
import { allMetadataProviders, bookdbMetadataProvider, booksLibraryType, builtInMetadataProviders, libraryTypesByName } from '../ui/testLibraryTypes';
import {
  defaultOrdering,
  effectiveProviders,
  libraryProviders,
  listedProviderIds,
  manualMatchKeys,
  orderingOptions,
  providersForKind,
  searchChoice,
  servingProviders,
  storedProviders,
  type MetadataProviderView,
} from './providers';

const types = libraryTypesByName();
const ids = (providers: readonly MetadataProviderView[]) => providers.map((p) => p.id);
const settings = (value: unknown) => ({ MetadataProviders: value }) as unknown as LibraryView['settings'];

const tvdb: MetadataProviderView = {
  id: 'org.example.tvdb',
  addonId: 'org.example.tvdb',
  label: 'TheTVDB',
  kinds: ['show', 'season', 'episode'],
  identityKeys: ['tvdb'],
  search: true,
  orderings: [
    { value: 'org.example.tvdb.dvd', label: 'TheTVDB, DVD order' },
    { value: 'org.example.tvdb.absolute', label: 'TheTVDB, absolute' },
  ],
  imageSizes: [],
  active: false,
};

describe('stored provider list (decision 4)', () => {
  it('reads a list of ids; anything else means the type default', () => {
    expect(storedProviders(settings(['tmdb', 'nfo']))).toEqual(['tmdb', 'nfo']);
    expect(storedProviders(settings([]))).toEqual([]);
    expect([storedProviders(settings('tmdb')), storedProviders(settings(['tmdb', 3])), storedProviders({}), storedProviders(undefined)]).toEqual([
      null,
      null,
      null,
      null,
    ]);
  });
});

describe('effective provider list', () => {
  it('serving providers are the ones with a kind of the type, in registry order', () => {
    expect(ids(servingProviders(allMetadataProviders, types.get('shows')))).toEqual(['nfo', 'tmdb']);
    expect(ids(servingProviders(allMetadataProviders, booksLibraryType))).toEqual(['bookdb']);
    expect(ids(servingProviders(allMetadataProviders, types.get('clips')))).toEqual([]);
    expect(ids(servingProviders(allMetadataProviders, undefined))).toEqual([]);
  });

  it('absent takes the type default, a stored list wins in its order without duplicates', () => {
    expect(listedProviderIds(null, types.get('movies'))).toEqual(['nfo', 'tmdb']);
    expect(listedProviderIds(['tmdb', 'tmdb', 'nfo'], types.get('movies'))).toEqual(['tmdb', 'nfo']);
    expect(ids(effectiveProviders(['tmdb', 'nfo'], types.get('movies'), allMetadataProviders))).toEqual(['tmdb', 'nfo']);
    expect(ids(effectiveProviders([], types.get('movies'), allMetadataProviders))).toEqual([]);
  });

  it('drops ids that are not registered or serve no kind of the type, also inactive ones stay', () => {
    expect(ids(effectiveProviders(['gone', 'bookdb', 'tmdb'], types.get('movies'), allMetadataProviders))).toEqual(['tmdb']);
    expect(ids(effectiveProviders(['org.example.tvdb', 'tmdb'], types.get('shows'), [...allMetadataProviders, tvdb]))).toEqual(['org.example.tvdb', 'tmdb']);
    expect(ids(effectiveProviders(null, booksLibraryType, builtInMetadataProviders))).toEqual([]);
  });

  it('of a library: nothing while the library or the providers load', () => {
    const library = { type: 'shows', settings: settings(['tmdb']) };
    expect(ids(libraryProviders(library, types.get('shows'), allMetadataProviders))).toEqual(['tmdb']);
    expect(libraryProviders(undefined, types.get('shows'), allMetadataProviders)).toEqual([]);
    expect(libraryProviders(library, types.get('shows'), undefined)).toEqual([]);
  });
});

describe('episode orderings (decision 8)', () => {
  it('the default is the first ordering of the first provider reporting one, else file, activity aside', () => {
    expect(defaultOrdering(effectiveProviders(null, types.get('shows'), allMetadataProviders))).toEqual({ value: 'tmdb.aired', label: 'TMDB, aired order' });
    expect(defaultOrdering([tvdb, ...builtInMetadataProviders])).toEqual({ value: 'org.example.tvdb.dvd', label: 'TheTVDB, DVD order' });
    expect(defaultOrdering(builtInMetadataProviders.filter((p) => p.id === 'nfo'))).toEqual({ value: 'file', label: null });
    expect(defaultOrdering([])).toEqual({ value: 'file', label: null });
  });

  it('options: file, then every ordering in list order, inactive providers marked', () => {
    expect(orderingOptions([builtInMetadataProviders[1] as MetadataProviderView, tvdb], '')).toEqual([
      { value: 'file', label: null, inactive: false, unavailable: false },
      { value: 'tmdb.aired', label: 'TMDB, aired order', inactive: false, unavailable: false },
      { value: 'org.example.tvdb.dvd', label: 'TheTVDB, DVD order', inactive: true, unavailable: false },
      { value: 'org.example.tvdb.absolute', label: 'TheTVDB, absolute', inactive: true, unavailable: false },
    ]);
  });

  it('a stored value no provider of the list reports stays as the last option, marked', () => {
    expect(orderingOptions([bookdbMetadataProvider], 'tmdb.aired').map((o) => [o.value, o.unavailable])).toEqual([
      ['file', false],
      ['bookdb.volume', false],
      ['tmdb.aired', true],
    ]);
    expect(orderingOptions([], 'file').map((o) => o.value)).toEqual(['file']);
  });
});

describe('fix-match providers (decision 7)', () => {
  const nfo = builtInMetadataProviders[0] as MetadataProviderView;
  const tmdb = builtInMetadataProviders[1] as MetadataProviderView;

  it('only providers serving the item kind take part', () => {
    expect(ids(providersForKind([nfo, tmdb, tvdb], 'show'))).toEqual(['nfo', 'tmdb', 'org.example.tvdb']);
    expect(ids(providersForKind([nfo, tmdb, tvdb], 'movie'))).toEqual(['nfo', 'tmdb']);
  });

  it('the search offers searching providers and preselects the first active one, else the first', () => {
    expect(searchChoice([nfo, tvdb, tmdb])).toEqual({ providers: [tvdb, tmdb], preselected: 'tmdb' });
    expect(searchChoice([tvdb])).toEqual({ providers: [tvdb], preselected: 'org.example.tvdb' });
    expect(searchChoice([nfo])).toEqual({ providers: [], preselected: null });
  });

  it('manual keys are the identity keys of the serving providers in list order, once each', () => {
    expect(manualMatchKeys([nfo, tvdb, tmdb])).toEqual(['tvdb', 'tmdb', 'imdb']);
    expect(manualMatchKeys([nfo])).toEqual([]);
  });
});
