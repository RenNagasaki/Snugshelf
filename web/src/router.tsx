import { createRootRoute, createRoute, createRouter, Outlet } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';

function RootLayout() {
  const { t } = useTranslation();
  return (
    <>
      <header>
        <h1>{t('app.name')}</h1>
      </header>
      <main>
        <Outlet />
      </main>
    </>
  );
}

function HomePage() {
  const { t } = useTranslation();
  return <p>{t('home.welcome')}</p>;
}

const rootRoute = createRootRoute({ component: RootLayout });
const homeRoute = createRoute({ getParentRoute: () => rootRoute, path: '/', component: HomePage });
const routeTree = rootRoute.addChildren([homeRoute]);

/** basepath = Http:BaseUrl aus dem Datenblock (ARCHITECTURE §8). */
export function createAppRouter(basepath: string) {
  return createRouter({ routeTree, basepath: basepath === '' ? '/' : basepath });
}

declare module '@tanstack/react-router' {
  interface Register {
    router: ReturnType<typeof createAppRouter>;
  }
}
