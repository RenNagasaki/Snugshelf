import { createRouter } from '@tanstack/react-router';
import * as about from './routes/about';
import * as account from './routes/account';
import * as activity from './routes/activity';
import * as appearance from './routes/appearance';
import { collectSlots } from './item/slots';
import * as auth from './routes/auth';
import * as browse from './routes/browse';
import * as cleanup from './routes/cleanup';
import * as discover from './routes/discover';
import * as importArea from './routes/import';
import * as jobs from './routes/jobs';
import * as item from './routes/item';
import * as itemEdit from './routes/item-edit';
import * as itemState from './routes/item-state';
import * as libraries from './routes/libraries';
import * as metadata from './routes/metadata';
import * as notices from './routes/notices';
import * as people from './routes/people';
import * as player from './routes/player';
import * as playlists from './routes/playlists';
import { rootRoute } from './routes/root';
import * as search from './routes/search';
import * as settings from './routes/settings';
import * as users from './routes/users';

/**
 * Sammelt nur (ROADMAP › „Paralleles Arbeiten“): Routen, Navigation und Slots (`item/slots.ts`) stehen je Bereich in
 * `routes/<bereich>.tsx`.
 * Ein neuer Bereich kommt in einer Welle 0 hierher, Pläne ändern nur ihre Bereichsdatei.
 */
const areas = [
  about,
  account,
  activity,
  appearance,
  auth,
  browse,
  cleanup,
  discover,
  importArea,
  item,
  itemEdit,
  itemState,
  jobs,
  libraries,
  metadata,
  notices,
  people,
  player,
  playlists,
  search,
  settings,
  users,
] as const;

const routeTree = rootRoute.addChildren([
  ...about.routes,
  ...account.routes,
  ...activity.routes,
  ...appearance.routes,
  ...auth.routes,
  ...browse.routes,
  ...cleanup.routes,
  ...discover.routes,
  ...importArea.routes,
  ...item.routes,
  ...itemEdit.routes,
  ...itemState.routes,
  ...jobs.routes,
  ...libraries.routes,
  ...metadata.routes,
  ...notices.routes,
  ...people.routes,
  ...player.routes,
  ...playlists.routes,
  ...search.routes,
  ...settings.routes,
  ...users.routes,
]);

const nav = areas.flatMap((area) => area.nav).sort((a, b) => a.order - b.order);
const slots = collectSlots(areas.map((area) => area.slots));

/** basepath = Http:BaseUrl aus dem Datenblock (ARCHITECTURE §8). */
export function createAppRouter(basepath: string) {
  return createRouter({ routeTree, basepath: basepath === '' ? '/' : basepath, context: { nav, slots }, scrollRestoration: true });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
