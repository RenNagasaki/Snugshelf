import { useQuery } from '@tanstack/react-query';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { useMe } from './me';

/** Darstellung für alle angemeldeten User (`GET /playback/presentation`, D125). */
export function usePresentation() {
  const { api } = useServices();
  return useQuery({
    queryKey: ['playback', 'presentation'],
    queryFn: async () => unwrap(await api.GET('/api/v1/playback/presentation')),
    staleTime: 60_000,
  });
}

/** Unscharfer Hintergrund an, solange der Server nichts anderes sagt. */
export function useBackdropEnabled(): boolean {
  return usePresentation().data?.backdropEnabled !== false;
}

/**
 * YouTube trailers embedded only once the server said so: while it is unknown or off the CSP may block the frame, the
 * page links to YouTube instead (D149).
 */
export function useTrailerEmbedEnabled(): boolean {
  return usePresentation().data?.trailerEmbedEnabled === true;
}

/**
 * Lautstärke der Titelmelodie (0 bis 100), `null` = aus: der Server hat sie abgeschaltet, der User im Konto, oder eines
 * von beiden ist noch nicht geladen (lieber still als ungefragt laut).
 */
export function useThemeVolume(): number | null {
  return themeVolumeFor(usePresentation().data, useMe().data);
}

export function themeVolumeFor(
  presentation: { readonly themeMusicEnabled: boolean; readonly themeVolume: number | string } | undefined,
  me: { readonly themeMusic?: boolean | null } | undefined,
): number | null {
  if (presentation === undefined || me === undefined) return null;
  if (!presentation.themeMusicEnabled || me.themeMusic === false) return null;
  return Number(presentation.themeVolume);
}
