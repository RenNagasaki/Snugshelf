import { createRouter } from '@tanstack/react-router';
import type { LoaderContext } from './app/preload';
import * as about from './routes/about';
import * as account from './routes/account';
import * as addons from './routes/addons';
import * as activity from './routes/activity';
import * as appearance from './routes/appearance';
import { collectSlots } from './item/slots';
import * as auth from './routes/auth';
import * as browse from './routes/browse';
import * as cleanup from './routes/cleanup';
import * as collections from './routes/collections';
import * as devices from './routes/devices';
import * as discover from './routes/discover';
import * as importArea from './routes/import';
import * as integrations from './routes/integrations';
import * as jobs from './routes/jobs';
import * as item from './routes/item';
import * as itemEdit from './routes/item-edit';
import * as itemState from './routes/item-state';
import * as libraries from './routes/libraries';
import * as liveTv from './routes/livetv';
import * as liveTvPlayer from './routes/livetv-player';
import * as metadata from './routes/metadata';
import * as notices from './routes/notices';
import * as people from './routes/people';
import * as player from './routes/player';
import * as playlists from './routes/playlists';
import * as requests from './routes/requests';
import { rootRoute } from './routes/root';
import * as search from './routes/search';
import * as settings from './routes/settings';
import * as social from './routes/social';
import * as users from './routes/users';
import * as youtube from './routes/youtube';

/**
 * Sammelt nur (ROADMAP › „Paralleles Arbeiten“): Routen, Navigation und Slots (`item/slots.ts`) stehen je Bereich in
 * `routes/<bereich>.tsx`.
 * Ein neuer Bereich kommt in einer Welle 0 hierher, Pläne ändern nur ihre Bereichsdatei.
 */
const areas = [
  about,
  account,
  activity,
  addons,
  appearance,
  auth,
  browse,
  cleanup,
  collections,
  devices,
  discover,
  importArea,
  integrations,
  item,
  itemEdit,
  itemState,
  jobs,
  libraries,
  liveTv,
  liveTvPlayer,
  metadata,
  notices,
  people,
  player,
  playlists,
  requests,
  search,
  settings,
  social,
  users,
  youtube,
] as const;

const routeTree = rootRoute.addChildren([
  ...about.routes,
  ...account.routes,
  ...addons.routes,
  ...activity.routes,
  ...appearance.routes,
  ...auth.routes,
  ...browse.routes,
  ...cleanup.routes,
  ...collections.routes,
  ...devices.routes,
  ...discover.routes,
  ...importArea.routes,
  ...integrations.routes,
  ...item.routes,
  ...itemEdit.routes,
  ...itemState.routes,
  ...jobs.routes,
  ...libraries.routes,
  ...liveTv.routes,
  ...liveTvPlayer.routes,
  ...metadata.routes,
  ...notices.routes,
  ...people.routes,
  ...player.routes,
  ...playlists.routes,
  ...requests.routes,
  ...search.routes,
  ...settings.routes,
  ...social.routes,
  ...users.routes,
  ...youtube.routes,
]);

const nav = areas.flatMap((area) => area.nav).sort((a, b) => a.order - b.order);
const slots = collectSlots(areas.map((area) => area.slots));

/**
 * basepath = Http:BaseUrl aus dem Datenblock (ARCHITECTURE §8). Vorladen beim Überfahren oder Fokussieren eines Links
 * (D128 Stufe 2): Die Loader füllen den Cache von React Query (`app/preload.ts`), `defaultPreloadStaleTime: 0` lässt
 * React Query über die Frische entscheiden, nicht den Router.
 */
export function createAppRouter(basepath: string, loader: LoaderContext) {
  return createRouter({
    routeTree,
    basepath: basepath === '' ? '/' : basepath,
    context: { nav, slots, ...loader },
    scrollRestoration: true,
    defaultPreload: 'intent',
    defaultPreloadStaleTime: 0,
  });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
