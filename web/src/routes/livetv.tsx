import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { LiveTvPage } from '../pages/livetv';
import { rootRoute, type NavEntry } from './root';

/** Area `livetv` (M6): channel list and guide `/livetv`, building blocks in `src/livetv/`, texts `locales/<language>/livetv.json`. */
const liveTvRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv',
  component: function LiveTvRoute() {
    return (
      <RequireAuth>
        <LiveTvPage />
      </RequireAuth>
    );
  },
});

export const routes = [liveTvRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
