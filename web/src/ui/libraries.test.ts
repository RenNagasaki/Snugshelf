import { describe, expect, it } from 'vitest';
import {
  arrManaged,
  countryName,
  countryOptions,
  draftFrom,
  hasLibraryPage,
  isBrowsableLibrary,
  libraryHome,
  parseFolders,
  toggleAccess,
  toLibraryInput,
  type LibraryView,
} from './libraries';

function library(extra: Partial<LibraryView> = {}): LibraryView {
  return {
    id: 'lib-1',
    name: 'Serien',
    type: 'shows',
    ratingCountry: 'AT',
    scanSchedule: null,
    arrKind: null,
    historyBaselineAt: null,
    folders: [{ id: 'f1', path: '/media/serien', initialScanCompletedAt: null }],
    deletingAt: null,
    deleteJobId: null,
    settings: { Language: 'de-DE', EpisodeOrdering: 'file' } as unknown as LibraryView['settings'],
    ...extra,
  };
}

describe('Bibliotheks-Formular', () => {
  it('Ordner: eine Zeile je Pfad, ohne Leerzeilen und Doppelte', () => {
    expect(parseFolders(' /a \n\n/b\r\n/a\n')).toEqual(['/a', '/b']);
  });

  it('ohne Änderung sendet es weder Land noch Einstellungen (Re-Review M-1)', () => {
    const original = library();
    const input = toLibraryInput(draftFrom(original), original);
    expect(input.ratingCountry).toBeNull();
    expect(input.settings).toBeNull();
    expect(input.folders).toEqual(['/media/serien']);
  });

  it('ein geändertes Land wird gesendet, in Großbuchstaben', () => {
    const original = library();
    expect(toLibraryInput({ ...draftFrom(original), ratingCountry: 'de' }, original).ratingCountry).toBe('DE');
  });

  it('neue Bibliothek: Standardland US bleibt beim Server (null), leere Felder werden null', () => {
    const input = toLibraryInput({ ...draftFrom(), name: ' Filme ', folders: '/media/filme' });
    expect(input).toEqual({
      name: 'Filme',
      type: 'movies',
      folders: ['/media/filme'],
      ratingCountry: null,
      scanSchedule: null,
      settings: null,
    });
  });

  it('Einstellungen behalten fremde Schlüssel, Leeren entfernt den Schlüssel', () => {
    const original = library();
    const changed = toLibraryInput({ ...draftFrom(original), episodeOrdering: '', fileNumbering: 'tvdb.dvd' }, original);
    expect(changed.settings).toEqual({ Language: 'de-DE', FileNumbering: 'tvdb.dvd' });
  });

  it('Sprache der Metadaten gilt für jeden Typ, leer heißt Sprache des Servers (D120)', () => {
    const movies = toLibraryInput({ ...draftFrom(), type: 'movies', language: 'fr-FR', folders: '/m' });
    expect(movies.settings).toEqual({ Language: 'fr-FR' });
    const original = library();
    expect(draftFrom(original).language).toBe('de-DE');
    expect(toLibraryInput({ ...draftFrom(original), language: '' }, original).settings).toEqual({ EpisodeOrdering: 'file' });
  });

  it('Filme tragen keine Serien-Einstellungen', () => {
    const input = toLibraryInput({ ...draftFrom(), type: 'movies', episodeOrdering: 'file', folders: '/m' });
    expect(input.settings).toBeNull();
  });
});

describe('clips library form', () => {
  const clips = () =>
    library({ type: 'clips', settings: { DefaultAgeRating: 16, Other: 'x' } as unknown as LibraryView['settings'] });

  it('reads the default age rating as text', () => {
    expect(draftFrom(clips()).defaultAgeRating).toBe('16');
    expect(draftFrom(library()).defaultAgeRating).toBe('');
  });

  it('not rated removes the key and keeps other keys', () => {
    const original = clips();
    expect(toLibraryInput({ ...draftFrom(original), defaultAgeRating: '' }, original).settings).toEqual({ Other: 'x' });
  });

  it('writes the default age rating as a number', () => {
    const original = clips();
    expect(toLibraryInput({ ...draftFrom(original), defaultAgeRating: '6' }, original).settings).toEqual({ DefaultAgeRating: 6, Other: 'x' });
  });

  it('unchanged sends no settings', () => {
    const original = clips();
    expect(toLibraryInput(draftFrom(original), original).settings).toBeNull();
  });

  it('sends no ordering, numbering, language or *arr instance', () => {
    const input = toLibraryInput({
      ...draftFrom(),
      type: 'clips',
      folders: '/clips',
      episodeOrdering: 'file',
      fileNumbering: 'tvdb.aired',
      language: 'de-DE',
      defaultAgeRating: '12',
    });
    expect(input.settings).toEqual({ DefaultAgeRating: 12 });
  });

  it('a movies library never carries a default age rating', () => {
    const input = toLibraryInput({ ...draftFrom(), type: 'movies', folders: '/m', defaultAgeRating: '16' });
    expect(input.settings).toBeNull();
  });

  it('only clips libraries are not browsable', () => {
    expect(isBrowsableLibrary({ type: 'clips' })).toBe(false);
    expect(isBrowsableLibrary({ type: 'movies' })).toBe(true);
    expect(isBrowsableLibrary({ type: 'shows' })).toBe(true);
  });
});

describe('youtube library (D155)', () => {
  it('saves without folders, scan schedule or language even when the draft still holds them', () => {
    const draft = { ...draftFrom(undefined), name: ' Clips ', type: 'youtube', folders: '/media/a', scanSchedule: '0 4 * * *', language: 'de' };
    const input = toLibraryInput(draft);
    expect([input.folders, input.scanSchedule, input.settings]).toEqual([[], null, null]);
  });

  it('opens its channel feed, is not browsable and keeps its sidebar page', () => {
    const youtube = library({ id: 'yt', type: 'youtube' });
    expect(libraryHome(youtube)).toEqual({ to: '/youtube/$libraryId', params: { libraryId: 'yt' } });
    expect(libraryHome(library({ id: 'm' }))).toEqual({ to: '/library/$id', params: { id: 'm' } });
    expect([isBrowsableLibrary(youtube), hasLibraryPage(youtube), hasLibraryPage(library({ type: 'clips' }))]).toEqual([false, true, false]);
  });
});

describe('Land der Altersfreigabe (D66 Punkt 10)', () => {
  it('leere Liste: keine Auswahl', () => {
    expect(countryOptions([], 'US')).toEqual([]);
  });

  it('fehlt der aktuelle Wert, steht er markiert in der Auswahl', () => {
    expect(countryOptions(['US', 'DE'], 'AT')).toEqual([
      { code: 'AT', supported: false },
      { code: 'DE', supported: true },
      { code: 'US', supported: true },
    ]);
    expect(countryOptions(['US', 'DE'], 'DE').every((o) => o.supported)).toBe(true);
  });

  it('Anzeigename per Intl.DisplayNames', () => {
    expect(countryName('DE', 'de')).toBe('Deutschland');
    expect(countryName('US', 'en')).toBe('United States');
  });
});

describe('Zugriff pro User', () => {
  it('setzt oder entfernt eine Bibliothek auf dem frischen Stand, ohne Bibliotheken im Löschen', () => {
    const deleting = new Set(['gone']);
    expect(toggleAccess(['b', 'gone'], 'a', true, deleting)).toEqual(['a', 'b']);
    expect(toggleAccess(['a', 'b'], 'a', false, deleting)).toEqual(['b']);
    expect(toggleAccess(['a'], 'a', true, deleting)).toEqual(['a']);
  });
});

describe('*arr coverage of a library (D145)', () => {
  const coverage = new Map([
    ['lib-a', { libraryId: 'lib-a', kind: 'radarr' as const, instanceIds: ['arr-1'], complete: false }],
    ['lib-b', { libraryId: 'lib-b', kind: 'radarr' as const, instanceIds: [], complete: true }],
    ['lib-c', { libraryId: 'lib-c', kind: 'sonarr' as const, instanceIds: [], complete: false }],
  ]);

  it('a covering instance makes a library managed, even when another instance did not answer', () => {
    expect(arrManaged('lib-a', coverage)).toBe('managed');
  });

  it('no covering instance: unmanaged when every instance answered, otherwise unknown', () => {
    expect(arrManaged('lib-b', coverage)).toBe('unmanaged');
    expect(arrManaged('lib-c', coverage)).toBe('unknown');
  });

  it('a library missing from the coverage or coverage not loaded is unknown', () => {
    expect(arrManaged('lib-x', coverage)).toBe('unknown');
    expect(arrManaged('lib-a', undefined)).toBe('unknown');
  });
});
