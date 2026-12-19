import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { RouterProvider } from '@tanstack/react-router';
import { bindThemeLanguageEvents } from './account/themeLanguage';
import { createApiClient } from './api/client';
import { bindHomeCarouselEvents } from './browse/carouselChoice';
import { ServicesProvider, type AppServices } from './app/context';
import { bindServerUpdate } from './app/serverUpdate';
import { takeCodeFromLocation } from './auth/fragment';
import { clearCacheOnSignOut } from './auth/signOutCache';
import { AuthSession } from './auth/session';
import { IndexedDbStore, MemoryStore } from './auth/storage';
import { readRuntimeConfig } from './config/runtimeConfig';
import { EventHub, EventTypes } from './events/eventHub';
import { initI18n } from './i18n';
import { bindUserLanguage } from './i18n/userLanguage';
import { createAppRouter } from './router';
import { applyAppearance, readCachedAppearance } from './ui/appearance';
import { bindItemEvents } from './ui/items';
import { bindSidebarEvents } from './ui/sidebar/api';
import '@fontsource-variable/inter/wght.css';
import '@fontsource-variable/space-grotesk/wght.css';
import './styles.css';

// Letzter bekannter Stand vor dem ersten Rendern, sonst blitzt der Standard auf (D116).
applyAppearance(readCachedAppearance());

const config = readRuntimeConfig();
// Einladungs-/Reset-Link: Code aus dem Fragment in den Speicher, Adresse ohne Code (§7).
takeCodeFromLocation(window.location, window.history, config.baseUrl);

const channel = (name: string) => (typeof BroadcastChannel === 'undefined' ? null : new BroadcastChannel(name));
const session = new AuthSession({
  baseUrl: config.baseUrl,
  store: typeof indexedDB === 'undefined' ? new MemoryStore() : new IndexedDbStore(),
  channel: channel('snugshelf-auth'),
});
const api = createApiClient({ baseUrl: config.baseUrl, fetch: session.fetch });
const events = new EventHub({ url: `${config.baseUrl}/api/v1/events`, session, channel: channel('snugshelf-events') });
const services: AppServices = { baseUrl: config.baseUrl, session, api, events };

// 30 s frisch: Seitenwechsel innerhalb davon laden nicht neu, Events (ui/items.ts) halten den Cache aktuell (D128).
const queryClient = new QueryClient({ defaultOptions: { queries: { retry: 1, refetchOnWindowFocus: false, staleTime: 30_000 } } });
events.subscribe((event) => {
  if (event.type === EventTypes.resync) void queryClient.invalidateQueries();
});

// item, item-merged, item-state, library-changed → Cache der Item-Abfragen (ui/items.ts).
bindItemEvents(events, queryClient);
bindSidebarEvents(events, queryClient);
bindHomeCarouselEvents(events, queryClient);
bindThemeLanguageEvents(events, queryClient);

// Abgemeldet: nichts aus dem Cache eines anderen Users zeigen.
clearCacheOnSignOut(session, queryClient);

const router = createAppRouter(config.baseUrl, { queryClient, services });
// Neue Server-Version: das neue Dokument beim nächsten Seitenwechsel, kein Reload mitten in der Seite (D128).
bindServerUpdate(events, router, (href) => {
  window.location.assign(href);
});

const rootElement = document.getElementById('root');
if (rootElement === null) throw new Error('#root fehlt in index.html');

void initI18n().then((i18n) => {
  document.documentElement.lang = i18n.language;
  bindUserLanguage({ i18n, client: queryClient, api, session, events, preferred: navigator.languages, root: document.documentElement });
  void session.init();
  events.start();
  createRoot(rootElement).render(
    <StrictMode>
      <ServicesProvider services={services}>
        <QueryClientProvider client={queryClient}>
          <RouterProvider router={router} />
        </QueryClientProvider>
      </ServicesProvider>
    </StrictMode>,
  );
});
