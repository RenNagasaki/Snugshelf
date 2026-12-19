import { createRoute, Link, redirect } from '@tanstack/react-router';
import type { ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import { CleanupBanner, KeepAction } from '../cleanup/CleanupSlots';
import type { ItemSlots } from '../item/slots';
import {
  AdminCleanupCandidates,
  AdminCleanupKeeps,
  AdminCleanupRule,
  AdminCleanupRules,
  AdminCleanupRun,
  AdminCleanupRuns,
  AdminCleanupTrash,
  KeepsPage,
} from '../pages/cleanup';
import { rootRoute, type NavEntry } from './root';

/**
 * Bereich `cleanup` (Lösch-Regeln, ROADMAP M4, Plan `m4-web`, Texte `locales/<sprache>/cleanup.json`): Admin
 * `/admin/cleanup/{rules,rules/$id,runs,runs/$id,candidates,keeps,trash}` (flach unter `rootRoute`, `/admin/cleanup`
 * leitet auf `rules`), `/keeps` (eigene Behalten-Markierungen, verlinkt aus `/account`), Slots `banner` und `actions`
 * (Behalten-Schalter) der Detailseite. Bausteine in `src/cleanup/`.
 */
const admin = (Page: ComponentType) =>
  function AdminPage() {
    return (
      <RequireAuth admin>
        <Page />
      </RequireAuth>
    );
  };

const adminCleanupRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/cleanup',
  beforeLoad: () => {
    // eslint-disable-next-line @typescript-eslint/only-throw-error -- so leitet TanStack Router um
    throw redirect({ to: '/admin/cleanup/rules' });
  },
});

const rulesRoute = createRoute({ getParentRoute: () => rootRoute, path: '/admin/cleanup/rules', component: admin(AdminCleanupRules) });

const ruleRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/cleanup/rules/$id',
  component: function RuleRoute() {
    const { id } = ruleRoute.useParams();
    return (
      <RequireAuth admin>
        <AdminCleanupRule key={id} id={id} />
      </RequireAuth>
    );
  },
});

const runsRoute = createRoute({ getParentRoute: () => rootRoute, path: '/admin/cleanup/runs', component: admin(AdminCleanupRuns) });

const runRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/cleanup/runs/$id',
  component: function RunRoute() {
    const { id } = runRoute.useParams();
    return (
      <RequireAuth admin>
        <AdminCleanupRun key={id} id={id} />
      </RequireAuth>
    );
  },
});

const candidatesRoute = createRoute({ getParentRoute: () => rootRoute, path: '/admin/cleanup/candidates', component: admin(AdminCleanupCandidates) });
const keepsAdminRoute = createRoute({ getParentRoute: () => rootRoute, path: '/admin/cleanup/keeps', component: admin(AdminCleanupKeeps) });
const trashRoute = createRoute({ getParentRoute: () => rootRoute, path: '/admin/cleanup/trash', component: admin(AdminCleanupTrash) });

const keepsRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/keeps',
  component: () => (
    <RequireAuth>
      <KeepsPage />
    </RequireAuth>
  ),
});

export const routes = [adminCleanupRoute, rulesRoute, ruleRoute, runsRoute, runRoute, candidatesRoute, keepsAdminRoute, trashRoute, keepsRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 75,
    group: 'admin',
    visible: 'admin',
    Link: function CleanupLink() {
      const { t } = useTranslation();
      return <Link to="/admin/cleanup/rules">{t('nav.cleanup')}</Link>;
    },
  },
];

export const slots: ItemSlots = {
  banner: [{ order: 10, Component: CleanupBanner }],
  actions: [{ order: 30, Component: KeepAction }],
};
