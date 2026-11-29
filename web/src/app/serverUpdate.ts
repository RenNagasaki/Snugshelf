import { EventTypes } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';

interface Navigation {
  readonly toLocation: { readonly publicHref: string };
  readonly pathChanged: boolean;
}

export interface UpdateRouter {
  subscribe(event: 'onBeforeNavigate', listener: (navigation: Navigation) => void): () => void;
}

/**
 * `server-updated` (D128 Stufe 5): kein harter Reload mitten in der Seite (Formulare, Wiedergabe, Scrollstelle bleiben).
 * Der nächste Seitenwechsel (anderer Pfad, nicht nur Suchparameter) lädt dann als Dokument-Navigation und holt so die
 * neue WebUI. `load` ist `window.location.assign`, im Test ersetzt.
 */
export function bindServerUpdate(
  events: { subscribe(listener: (event: ServerEvent) => void): () => void },
  router: UpdateRouter,
  load: (href: string) => void,
): () => void {
  let outdated = false;
  const offEvents = events.subscribe((event) => {
    if (event.type === EventTypes.serverUpdated) outdated = true;
  });
  const offRouter = router.subscribe('onBeforeNavigate', (navigation) => {
    if (outdated && navigation.pathChanged) load(navigation.toLocation.publicHref);
  });
  return () => {
    offEvents();
    offRouter();
  };
}
