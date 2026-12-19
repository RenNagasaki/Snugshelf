import { createRoute, Link, useRouterState } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { ChannelEditorPage } from '../livetv/channels/ChannelEditorPage';
import { ManageChannelsPage } from '../livetv/channels/ManageChannelsPage';
import { ClipTagsPage } from '../livetv/clips/ClipTagsPage';
import { FillerPresetsPage } from '../livetv/fillers/FillerPresetsPage';
import { GuidePage } from '../livetv/guide/GuidePage';
import { parseClipTagsSearch } from '../livetv/model';
import { ScheduleEditorPage } from '../livetv/schedule/ScheduleEditorPage';
import { LiveTvPage } from '../pages/livetv';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `livetv` (M6, plan `m6-web`): channel list `/livetv`, guide, channel management, schedule, filler presets and
 * clip tags; building blocks in `src/livetv/`, texts `locales/<language>/livetv.json` and `livetv-filler.json`.
 * `/livetv/$id` is the player of area `livetv-player`; the static segments here win over it.
 */
const listRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv',
  component: () => (
    <RequireAuth>
      <LiveTvPage />
    </RequireAuth>
  ),
});

const guideRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/guide',
  component: () => (
    <RequireAuth>
      <GuidePage />
    </RequireAuth>
  ),
});

const manageRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/channels',
  component: () => (
    <RequireAuth>
      <ManageChannelsPage />
    </RequireAuth>
  ),
});

const newChannelRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/channels/new',
  component: () => (
    <RequireAuth>
      <ChannelEditorPage />
    </RequireAuth>
  ),
});

const channelRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/channels/$id',
  component: function ChannelRoute() {
    const { id } = channelRoute.useParams();
    return (
      <RequireAuth>
        <ChannelEditorPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

const scheduleRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/channels/$id/schedule',
  component: function ScheduleRoute() {
    const { id } = scheduleRoute.useParams();
    return (
      <RequireAuth>
        <ScheduleEditorPage key={id} id={id} />
      </RequireAuth>
    );
  },
});

const fillersRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/fillers',
  component: () => (
    <RequireAuth>
      <FillerPresetsPage />
    </RequireAuth>
  ),
});

const clipsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/livetv/clips',
  validateSearch: parseClipTagsSearch,
  component: () => (
    <RequireAuth>
      <ClipTagsPage />
    </RequireAuth>
  ),
});

export const routes = [listRoute, guideRoute, manageRoute, newChannelRoute, channelRoute, scheduleRoute, fillersRoute, clipsRoute] as const;

/** The player of area `livetv-player`; every other `/livetv` page counts as "Live TV". */
const playerRouteId = '/livetv/$id';

/** Sidebar list (D150): one entry `livetv` (8) that opens the guide and is current on every Live TV page but the player. */
export const nav: readonly NavEntry[] = [
  {
    order: 8,
    group: 'main',
    visible: 'signedIn',
    useLinks: function useLiveTvLinks() {
      const { t } = useTranslation();
      const leaf = useRouterState({ select: (s) => s.matches.at(-1)?.routeId });
      const current = leaf !== undefined && leaf.startsWith('/livetv') && leaf !== playerRouteId;
      const label = t('nav.livetv');
      return [
        {
          key: 'livetv',
          label,
          link: (
            <Link to="/livetv/guide" aria-current={current ? 'page' : undefined} className={current ? 'active' : undefined}>
              {label}
            </Link>
          ),
        },
      ];
    },
  },
];

export const slots: ItemSlots = {};
