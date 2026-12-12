import type { LibraryInput, LibraryView } from '../ui/libraries';

const animeKey = 'Anime';

/** Movie and show libraries carry the anime switch (D155 (j), server `AnimeSettingsValidator`). */
export function hasAnimeSwitch(type: string): boolean {
  return type === 'movies' || type === 'shows';
}

/** Library setting "Anime": only JSON `true` switches it on. */
export function isAnimeLibrary(library: Pick<LibraryView, 'settings'>): boolean {
  return (library.settings as Record<string, unknown> | undefined)?.[animeKey] === true;
}

/**
 * Body with the anime switch: `Anime: true` while on, the key removed while off (absent = off). The body stays as it is
 * when the switch did not change, so `settings: null` still means "unchanged".
 */
export function withAnime(body: LibraryInput, original: Pick<LibraryView, 'settings'> | undefined, anime: boolean): LibraryInput {
  const on = hasAnimeSwitch(body.type ?? '') && anime;
  if (on === (original !== undefined && isAnimeLibrary(original))) return body;
  const base = (body.settings ?? original?.settings ?? {}) as Record<string, unknown>;
  const kept: [string, unknown][] = Object.entries(base).filter(([key]) => key !== animeKey);
  const settings = Object.fromEntries(on ? [...kept, [animeKey, true]] : kept);
  return { ...body, settings: settings as NonNullable<LibraryInput['settings']> };
}
