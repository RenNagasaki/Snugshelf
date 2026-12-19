import type { QueryClient } from '@tanstack/react-query';
import type { ApiClient } from '../api/client';
import type { AppServices } from './context';

/** Was ein Loader braucht (Router-Kontext, `router.tsx`). */
export interface LoaderContext {
  readonly queryClient: QueryClient;
  readonly services: Pick<AppServices, 'api' | 'session'>;
}

/**
 * So lange wartet eine Navigation höchstens auf die Daten der neuen Seite (D128 Stufe 2). Danach wechselt sie trotzdem
 * und die Seite zeigt ihr Skelett, bis die Daten da sind: ohne `pendingComponent` stünde sonst die alte Seite.
 */
export const loaderWaitMs = 300;

/**
 * Lädt die Abfragen einer Seite vorab (Loader, auch beim Überfahren eines Links). Nur angemeldet, sonst leitet
 * `RequireAuth` ohnehin um, und nie bei `stay` (nur Suchparameter geändert: die Seite hält ihre alten Daten, die
 * Bedienelemente folgen der URL sofort). Fehler schluckt der Loader, die Seite zeigt sie über ihre eigene Abfrage.
 */
export function preload(
  context: LoaderContext,
  cause: 'preload' | 'enter' | 'stay',
  load: (client: QueryClient, api: ApiClient) => Promise<unknown>,
  waitMs = loaderWaitMs,
): Promise<void> {
  if (cause === 'stay' || context.services.session.getState().status !== 'signedIn') return Promise.resolve();
  return new Promise<void>((resolve) => {
    const timer = setTimeout(resolve, waitMs);
    load(context.queryClient, context.services.api)
      .catch(() => undefined)
      .finally(() => {
        clearTimeout(timer);
        resolve();
      });
  });
}
