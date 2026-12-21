import { librarySettingOn } from '../discover/catalogueLists';
import type { LibraryInput, LibraryTypeView, LibraryView } from '../ui/libraries';

const animeKey = 'Anime';

/** Types whose items match a content kind (movies, shows) carry the anime switch (D155 (j), server `AnimeSettingsValidator`). */
export function hasAnimeSwitch(type: LibraryTypeView | undefined): boolean {
  return type?.contentKind != null;
}

/** Library setting "Anime": only JSON `true` switches it on. */
export function isAnimeLibrary(library: Pick<LibraryView, 'settings'>): boolean {
  return librarySettingOn(library.settings, animeKey);
}

/**
 * Body with the anime switch: `Anime: true` while on, the key removed while off (absent = off). The body stays as it is
 * when the switch did not change, so `settings: null` still means "unchanged".
 */
export function withAnime(
  body: LibraryInput,
  original: Pick<LibraryView, 'settings'> | undefined,
  anime: boolean,
  type: LibraryTypeView | undefined,
): LibraryInput {
  const on = hasAnimeSwitch(type) && anime;
  if (on === (original !== undefined && isAnimeLibrary(original))) return body;
  const base = (body.settings ?? original?.settings ?? {}) as Record<string, unknown>;
  const kept: [string, unknown][] = Object.entries(base).filter(([key]) => key !== animeKey);
  const settings = Object.fromEntries(on ? [...kept, [animeKey, true]] : kept);
  return { ...body, settings: settings as NonNullable<LibraryInput['settings']> };
}
