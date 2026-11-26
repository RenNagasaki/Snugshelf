import { useQuery } from '@tanstack/react-query';
import { useEffect } from 'react';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';

export type AppearanceView = components['schemas']['AppearanceView'];
export type AppearanceInput = Omit<AppearanceView, 'updatedAt'>;

/** Schlüssel wie `Core/Appearance/AppearanceValues` (D116). Unbekannte Werte vom Server fallen auf den ersten zurück. */
export const accents = ['lilac', 'mint', 'sky', 'coral', 'honey', 'pink'] as const;
export const modes = ['dark', 'light'] as const;
export const corners = ['round', 'soft', 'square'] as const;
export const headings = ['expressive', 'neutral'] as const;
export const serverNameMaxLength = 60;

export const defaultAppearance: AppearanceInput = {
  accent: 'lilac',
  mode: 'dark',
  corners: 'round',
  headings: 'expressive',
  serverName: null,
  homeHero: true,
};

/** Vorlagen der Admin-Seite: Bündel von Werten, kein eigener Server-Zustand. */
export const presets = [
  { id: 'snugshelf', values: { accent: 'lilac', mode: 'dark', corners: 'round', headings: 'expressive' } },
  { id: 'cinema', values: { accent: 'coral', mode: 'dark', corners: 'square', headings: 'neutral' } },
  { id: 'daylight', values: { accent: 'sky', mode: 'light', corners: 'soft', headings: 'neutral' } },
] as const;

const storageKey = 'snugshelf-appearance';

function known<T extends string>(values: readonly [T, ...T[]], value: unknown): T {
  return values.find((v) => v === value) ?? values[0];
}

/** Nur bekannte Schlüssel, damit ein neuerer Server die Oberfläche nicht ohne Stil lässt. */
export function normalizeAppearance(view: Partial<AppearanceInput> | null | undefined): AppearanceInput {
  const name = typeof view?.serverName === 'string' && view.serverName.trim() !== '' ? view.serverName.trim() : null;
  return {
    accent: known(accents, view?.accent),
    mode: known(modes, view?.mode),
    corners: known(corners, view?.corners),
    headings: known(headings, view?.headings),
    serverName: name,
    homeHero: typeof view?.homeHero === 'boolean' ? view.homeHero : true,
  };
}

/** Setzt die Data-Attribute an `<html>`, die `styles.css` in Farben, Ecken und Schrift übersetzt (keine Inline-Styles, CSP). */
export function applyAppearance(view: AppearanceInput, root: HTMLElement = document.documentElement): void {
  const value = normalizeAppearance(view);
  root.dataset.accent = value.accent;
  root.dataset.mode = value.mode;
  root.dataset.corners = value.corners;
  root.dataset.headings = value.headings;
}

/** Letzter bekannter Stand, damit die Seite beim Laden nicht erst im Standard aufblitzt. */
const browserStorage = (): Storage | null => (typeof localStorage === 'undefined' ? null : localStorage);

export function readCachedAppearance(storage: Pick<Storage, 'getItem'> | null = browserStorage()): AppearanceInput {
  try {
    const raw = storage?.getItem(storageKey) ?? null;
    return normalizeAppearance(raw === null ? null : (JSON.parse(raw) as Partial<AppearanceInput>));
  } catch {
    return defaultAppearance;
  }
}

export function cacheAppearance(view: AppearanceInput, storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(storageKey, JSON.stringify(normalizeAppearance(view)));
  } catch {
    // Privater Modus oder voller Speicher: dann eben ohne Vorab-Stand.
  }
}

export const appearanceKey = ['appearance'] as const;

/** `GET /appearance` (ohne Anmeldung lesbar), wendet jeden geladenen Stand an und merkt ihn sich. */
export function useAppearance() {
  const { api } = useServices();
  const query = useQuery({
    queryKey: appearanceKey,
    queryFn: async () => unwrap(await api.GET('/api/v1/appearance')),
    staleTime: 60_000,
  });
  const data = query.data;
  useEffect(() => {
    if (data === undefined) return;
    const value = normalizeAppearance(data);
    applyAppearance(value);
    cacheAppearance(value);
  }, [data]);
  return query;
}
