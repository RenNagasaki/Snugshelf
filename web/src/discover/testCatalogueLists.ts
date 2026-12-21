import type { components } from '../api/schema.gen';

// Types straight from the schema, so e2e/helpers.ts can import this file without the app modules.
type CatalogueList = components['schemas']['DiscoverListInfo'];
type CatalogueProvider = components['schemas']['DiscoverProviderView'];
type DiscoverListsView = components['schemas']['DiscoverListsView'];

type Legacy = NonNullable<CatalogueList['legacy']>;

const labels: Record<string, string> = {
  trending: 'Trending', popular: 'Popular', topRated: 'Top rated', onTheAir: 'On the air', airingToday: 'Airing today', currentSeason: 'Current season',
};
const groupLabels = { movies: 'Movies', shows: 'Shows', anime: 'Anime' } as const;
const names: Record<Legacy['list'], string> = {
  trending: 'trending', popular: 'popular', topRated: 'top-rated', nowPlaying: 'now-playing', upcoming: 'upcoming', onTheAir: 'on-the-air',
  airingToday: 'airing-today', currentSeason: 'current-season',
};

function label(list: Legacy['list'], movie: boolean): string {
  if (list === 'nowPlaying') return movie ? 'In cinemas' : 'On the air';
  if (list === 'upcoming') return movie ? 'Coming soon' : 'New soon';
  return labels[list] ?? list;
}

function of(category: Legacy['category'], list: Legacy['list'], kind: Legacy['kind'], places: string[]): CatalogueList {
  const contentKind = kind === 'movie' ? 'movie' : 'series';
  return {
    key: `${category}.${names[list]}.${contentKind}`, label: label(list, kind === 'movie'), group: category, groupLabel: groupLabels[category], contentKind, places,
    libraryCondition: { settingKey: 'Anime', value: category === 'anime' }, legacy: { category, list, kind },
  };
}

const both = ['discover', 'library'];
const discoverOnly = ['discover'];
const libraryOnly = ['library'];

/** The answer of `GET /discover/lists` with the built-in TMDB catalogue in English, in the server's order. */
export const tmdbProvider: CatalogueProvider = {
  id: 'tmdb',
  label: 'TMDB',
  lists: [
    of('movies', 'trending', 'movie', both), of('movies', 'popular', 'movie', both), of('movies', 'topRated', 'movie', both),
    of('movies', 'nowPlaying', 'movie', both), of('movies', 'upcoming', 'movie', both),
    of('shows', 'trending', 'show', both), of('shows', 'popular', 'show', both), of('shows', 'topRated', 'show', both),
    of('shows', 'nowPlaying', 'show', discoverOnly), of('shows', 'onTheAir', 'show', libraryOnly), of('shows', 'airingToday', 'show', libraryOnly),
    of('shows', 'upcoming', 'show', both),
    of('anime', 'trending', 'show', both), of('anime', 'popular', 'show', both), of('anime', 'topRated', 'show', both),
    of('anime', 'nowPlaying', 'show', discoverOnly), of('anime', 'onTheAir', 'show', libraryOnly), of('anime', 'airingToday', 'show', libraryOnly),
    of('anime', 'upcoming', 'show', both), of('anime', 'currentSeason', 'show', libraryOnly),
    of('anime', 'trending', 'movie', both), of('anime', 'popular', 'movie', both), of('anime', 'topRated', 'movie', both),
    of('anime', 'nowPlaying', 'movie', both), of('anime', 'upcoming', 'movie', both), of('anime', 'currentSeason', 'movie', libraryOnly),
  ],
};

/** A second catalogue (addon) with one ungrouped Discover list and one library list for series. */
export const bookProvider: CatalogueProvider = {
  id: 'bookdb',
  label: 'BookDB',
  lists: [
    { key: 'new-books', label: 'New books', group: null, groupLabel: null, contentKind: 'series', places: ['discover', 'library'], libraryCondition: null, legacy: null },
  ],
};

export const tmdbLists: DiscoverListsView = { providers: [tmdbProvider] };
export const noLists: DiscoverListsView = { providers: [] };
