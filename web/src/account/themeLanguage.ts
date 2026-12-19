import type { QueryClient } from '@tanstack/react-query';
import type { UserView } from '../api/client';
import type { ServerEvent } from '../events/sse';
import { itemKeys } from '../ui/items';

/** Client event of the own theme option (server `ClientEventTypes.ThemeLanguage`, D162). */
export const themeLanguageEvent = 'theme-language';

const meKey = ['users', 'me'] as const;

/** `ownLanguage` of the `theme-language` event or of `PUT /users/me/theme-language`; `null` for anything else. */
export function parseThemeLanguage(value: unknown): boolean | null {
  if (typeof value !== 'object' || value === null) return null;
  const { ownLanguage } = value as { ownLanguage?: unknown };
  return typeof ownLanguage === 'boolean' ? ownLanguage : null;
}

/**
 * Stores the option in the cached `/users/me` and refetches the item queries: their `themeUrl` carries the variant
 * the option selects (`v`).
 */
export function applyThemeLanguage(client: QueryClient, ownLanguage: boolean): void {
  client.setQueryData<UserView>(meKey, (me) => (me === undefined ? me : { ...me, themeOwnLanguage: ownLanguage }));
  void client.invalidateQueries({ queryKey: itemKeys.all });
}

/** `theme-language` events of other tabs and devices; the echo of an own save that is already applied changes nothing. */
export function bindThemeLanguageEvents(events: { subscribe(listener: (event: ServerEvent) => void): () => void }, client: QueryClient): () => void {
  return events.subscribe((event) => {
    if (event.type !== themeLanguageEvent) return;
    let ownLanguage: boolean | null;
    try {
      ownLanguage = parseThemeLanguage(JSON.parse(event.data));
    } catch {
      return;
    }
    if (ownLanguage === null) return;
    const me = client.getQueryData<UserView>(meKey);
    if (me !== undefined && (me.themeOwnLanguage ?? false) === ownLanguage) return;
    applyThemeLanguage(client, ownLanguage);
  });
}
