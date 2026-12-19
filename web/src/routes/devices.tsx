import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { RequireAuth } from '../app/guards';
import type { ItemSlots } from '../item/slots';
import { useState } from 'react';
import { clearPendingCode, peekPendingCode } from '../auth/fragment';
import { AdminDevicesPage, DevicesPage, LinkDevicePage } from '../pages/devices';
import { rootRoute, type NavEntry } from './root';

/**
 * Area `devices` (D138): own devices and API keys `/devices` (settings sidebar 20), approving a device code `/link?code=` (no
 * nav entry, the device shows the link) and all devices `/admin/devices` (nav admin 25). Texts `locales/<lang>/devices.json`.
 */
const devicesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/devices',
  component: () => (
    <RequireAuth>
      <DevicesPage />
    </RequireAuth>
  ),
});

/** Mounted only when signed in, so a code from `#/link?code=` survives the detour over the sign-in page. */
function LinkWithPendingCode({ code }: { readonly code?: string }) {
  const [initial] = useState(() => {
    const pendingCode = peekPendingCode('link');
    clearPendingCode('link');
    return code ?? (pendingCode === '' ? undefined : pendingCode);
  });
  return <LinkDevicePage {...(initial === undefined ? {} : { code: initial })} />;
}

const linkRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/link',
  validateSearch: (search: Record<string, unknown>): { code?: string } =>
    typeof search.code === 'string' && search.code !== '' ? { code: search.code } : {},
  component: function LinkRoute() {
    const { code } = linkRoute.useSearch();
    return (
      <RequireAuth>
        <LinkWithPendingCode {...(code === undefined ? {} : { code })} />
      </RequireAuth>
    );
  },
});

const adminDevicesRoute = createRoute({
  getParentRoute: () => rootRoute,
  path: '/admin/devices',
  component: () => (
    <RequireAuth admin>
      <AdminDevicesPage />
    </RequireAuth>
  ),
});

export const routes = [devicesRoute, linkRoute, adminDevicesRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 20,
    group: 'settings',
    visible: 'signedIn',
    paths: ['/devices'],
    Link: function DevicesLink() {
      const { t } = useTranslation();
      return <Link to="/devices">{t('nav.devices')}</Link>;
    },
  },
  {
    order: 25,
    group: 'admin',
    visible: 'admin',
    Link: function AdminDevicesLink() {
      const { t } = useTranslation();
      return <Link to="/admin/devices">{t('nav.adminDevices')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
