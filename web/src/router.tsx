import { createRouter } from '@tanstack/react-router';
import * as about from './routes/about';
import * as account from './routes/account';
import * as auth from './routes/auth';
import * as jobs from './routes/jobs';
import * as libraries from './routes/libraries';
import * as metadata from './routes/metadata';
import * as notices from './routes/notices';
import { rootRoute } from './routes/root';
import * as users from './routes/users';

/**
 * Sammelt nur (ROADMAP › „Paralleles Arbeiten“): Routen und Navigation stehen je Bereich in `routes/<bereich>.tsx`.
 * Ein neuer Bereich kommt in einer Welle 0 hierher, Pläne ändern nur ihre Bereichsdatei.
 */
const areas = [about, account, auth, jobs, libraries, metadata, notices, users] as const;

const routeTree = rootRoute.addChildren([
  ...about.routes,
  ...account.routes,
  ...auth.routes,
  ...jobs.routes,
  ...libraries.routes,
  ...metadata.routes,
  ...notices.routes,
  ...users.routes,
]);

const nav = areas.flatMap((area) => area.nav).sort((a, b) => a.order - b.order);

/** basepath = Http:BaseUrl aus dem Datenblock (ARCHITECTURE §8). */
export function createAppRouter(basepath: string) {
  return createRouter({ routeTree, basepath: basepath === '' ? '/' : basepath, context: { nav } });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
