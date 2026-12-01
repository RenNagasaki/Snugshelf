import { createRoute } from '@tanstack/react-router';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { LiveTvPlayerPage } from '../pages/livetv-player';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `livetv-player` (M6): a channel playing `/livetv/$id`, building blocks in `src/livetv-player/`, texts
 * `locales/<language>/livetv-player.json`.
 */
const liveTvPlayerRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/$id',
  component: function LiveTvPlayerRoute() {
    const { id } = liveTvPlayerRoute.useParams();
    return (
      <RequireAuth>
        <LiveTvPlayerPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

export const routes = [liveTvPlayerRoute] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {};
