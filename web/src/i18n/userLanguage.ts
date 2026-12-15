import { hashKey, type QueryClient } from '@tanstack/react-query';
import type { i18n as I18n } from 'i18next';
import type { ApiClient, UserView } from '../api/client';
import type { AuthState } from '../auth/session';
import type { ServerEvent } from '../events/sse';
import { meQuery } from '../ui/me';
import { pickLanguage, supportedLanguages, type SupportedLanguage } from './index';

export const userLanguageEvent = 'user-language';

/** The stored user language (D162, `null` = server default) and the UI language that applies. */
export interface UserLanguage {
  readonly language: SupportedLanguage | null;
  readonly effectiveLanguage: SupportedLanguage;
}

const meKey = ['users', 'me'] as const;
const meHash = hashKey(meKey);

function isSupported(value: unknown): value is SupportedLanguage {
  return supportedLanguages.some((l) => l === value);
}

/** Body of `user-language` or the answer of `PUT /users/me/language`; `null` for anything else. */
export function parseUserLanguage(value: unknown): UserLanguage | null {
  if (typeof value !== 'object' || value === null) return null;
  const { language, effectiveLanguage } = value as Record<string, unknown>;
  if (!isSupported(effectiveLanguage) || (language !== null && !isSupported(language))) return null;
  return { language, effectiveLanguage };
}

/** Writes the language into the cached `/users/me`; the binding below switches the UI from there. */
export function writeUserLanguage(client: QueryClient, value: UserLanguage): void {
  client.setQueryData<UserView>(meKey, (me) => (me === undefined ? me : { ...me, language: value.language, effectiveLanguage: value.effectiveLanguage }));
}

interface BindOptions {
  readonly i18n: I18n;
  readonly client: QueryClient;
  readonly api: ApiClient;
  readonly session: { getState(): AuthState; subscribe(listener: () => void): () => void };
  readonly events: { subscribe(listener: (event: ServerEvent) => void): () => void };
  /** Browser languages, used while nobody is signed in. */
  readonly preferred: readonly string[];
  /** Receives the `lang` attribute, normally `document.documentElement`. */
  readonly root: { lang: string };
}

/**
 * Signed in, the UI language follows `effectiveLanguage` of `/users/me` (D162): loaded after every sign-in, updated by
 * the account page and by `user-language` events of other tabs and devices. Signed out, the browser language applies.
 */
export function bindUserLanguage(options: BindOptions): () => void {
  const { i18n, client, api, session, events, preferred, root } = options;
  const apply = (language: string) => {
    root.lang = language;
    if (i18n.language !== language) void i18n.changeLanguage(language);
  };
  const fromMe = (data: unknown) => {
    const effective = (data as Partial<UserView> | undefined)?.effectiveLanguage;
    if (isSupported(effective)) apply(effective);
  };

  const stopCache = client.getQueryCache().subscribe((event) => {
    if (event.type === 'updated' && event.query.queryHash === meHash) fromMe(event.query.state.data);
  });

  const loadMe = () => {
    void client.query(meQuery(api)).catch(() => undefined);
  };

  let previous = session.getState().status;
  const onSession = () => {
    const status = session.getState().status;
    if (status === 'signedIn' && previous !== 'signedIn') loadMe();
    if (status === 'signedOut' && previous === 'signedIn') apply(pickLanguage(preferred));
    previous = status;
  };
  const stopSession = session.subscribe(onSession);
  if (previous === 'signedIn') loadMe();
  fromMe(client.getQueryData(meKey));

  const stopEvents = events.subscribe((event) => {
    if (event.type !== userLanguageEvent) return;
    let value: UserLanguage | null;
    try {
      value = parseUserLanguage(JSON.parse(event.data));
    } catch {
      return;
    }
    if (value === null) return;
    if (client.getQueryData(meKey) === undefined) apply(value.effectiveLanguage);
    else writeUserLanguage(client, value);
  });

  return () => {
    stopCache();
    stopSession();
    stopEvents();
  };
}
