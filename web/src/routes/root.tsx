import { createRootRouteWithContext, Link, Outlet, useMatchRoute, useNavigate, useRouterState } from '@tanstack/react-router';
import type { ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import type { LoaderContext } from '../app/preload';
import { ItemSlotsContext, type CollectedSlots } from '../item/slots';
import { hasSecureContext } from '../platform/secure';
import { useAppearance } from '../ui/appearance';
import { graphemes } from '../ui/format';
import { useDisclosure } from '../ui/disclosure';
import { useMe } from '../ui/me';
import { PageBackdropHost } from '../ui/PageBackdrop';
import type { SidebarLink } from '../ui/sidebar/order';
import { SidebarList, useSidebarLinks } from '../ui/sidebar/SidebarList';
import { ThemeMusicHost } from '../ui/ThemeMusic';

/**
 * Navigation entry of an area (`routes/<area>.tsx` > `nav`). `order` sets the default order (leave gaps), `visible`
 * the visibility, `group` the place (D129, D150): `main` = the one flat list every user orders (`useLinks`, links with
 * stable keys), `account` at the bottom (Settings, About), `settings` the sidebar of the settings pages (shown on its
 * `paths`), `admin` the sidebar of the administration (only under `/admin`). `Link` renders the link with its text.
 */
export type NavEntry =
  | {
      readonly order: number;
      readonly group: 'main';
      readonly visible: 'always' | 'signedIn' | 'admin';
      readonly useLinks: () => readonly SidebarLink[];
    }
  | {
      readonly order: number;
      readonly group: 'admin' | 'account' | 'settings';
      readonly visible: 'always' | 'signedIn' | 'admin';
      readonly Link: ComponentType;
      /** Group `settings`: paths (exact) that show the settings sidebar. */
      readonly paths?: readonly string[];
    };

/** The player stage does not cover the window in page mode, so these routes paint no backdrop (D151). */
const noBackdropRoutes: readonly string[] = ['/play/$id', '/livetv/$id'];

type LinkEntry = Extract<NavEntry, { readonly Link: ComponentType }>;
type MainEntry = Extract<NavEntry, { readonly group: 'main' }>;

export interface RouterContext extends LoaderContext {
  readonly nav: readonly NavEntry[];
  /** Slots aller Bereiche (`item/slots.ts`), für die Seiten über `ItemSlotsContext`. */
  readonly slots: CollectedSlots;
}

/** Zwei Buchstaben aus dem Anzeigenamen, für den runden Profil-Knopf. */
export function initials(name: string): string {
  const words = name.trim().split(/\s+/).filter((w) => w !== '');
  const first = graphemes(words.at(0) ?? '');
  const last = graphemes(words.at(-1) ?? '');
  const letters = words.length > 1 ? [first[0] ?? '', last[0] ?? ''] : first.slice(0, 2);
  return letters.join('').toLocaleUpperCase();
}

function BrandMark() {
  return (
    <svg aria-hidden="true" width="28" height="28" viewBox="0 0 28 28" fill="none" strokeWidth="2.2" strokeLinecap="round">
      <path d="M4 22h20" />
      <rect x="6" y="8" width="4" height="14" rx="1.5" />
      <rect x="12" y="5" width="4" height="17" rx="1.5" />
      <path d="M19 10l3.5 12" />
    </svg>
  );
}

function MenuIcon() {
  return (
    <svg aria-hidden="true" width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round">
      <path d="M4 7h16M4 12h16M4 17h16" />
    </svg>
  );
}

/** Gruppe der Seitenleiste mit Label (Großbuchstaben); leer = gar nicht. */
function NavGroup({ label, entries }: { readonly label?: string | undefined; readonly entries: readonly LinkEntry[] }) {
  if (entries.length === 0) return null;
  return (
    <div className="sidebar-group">
      {label !== undefined && <p className="eyebrow sidebar-label">{label}</p>}
      {entries.map((entry) => (
        <entry.Link key={entry.order} />
      ))}
    </div>
  );
}

/** The flat main list once signed in; signed out an empty navigation (the shell renders before the auth check). */
function MainNav({ entries, isShown, userId, label }: {
  readonly entries: readonly MainEntry[];
  readonly isShown: (entry: NavEntry) => boolean;
  readonly userId: string | undefined;
  readonly label: string;
}) {
  if (userId === undefined) return <nav aria-label={label} className="sidebar-nav" />;
  return <SignedInNav key={userId} entries={entries} isShown={isShown} userId={userId} label={label} />;
}

function SignedInNav({ entries, isShown, userId, label }: {
  readonly entries: readonly MainEntry[];
  readonly isShown: (entry: NavEntry) => boolean;
  readonly userId: string;
  readonly label: string;
}) {
  const perEntry = useSidebarLinks(entries);
  const links = entries.flatMap((entry, i) => (isShown(entry) ? (perEntry[i] ?? []) : []));
  return <SidebarList links={links} userId={userId} label={label} />;
}

/** Eigene Leiste eines Bereichs (Verwaltung, Einstellungen): Rückweg zur App, darunter nur seine Einträge. */
function SectionNav({ label, groupLabel, entries }: { readonly label: string; readonly groupLabel?: string; readonly entries: readonly LinkEntry[] }) {
  const { t } = useTranslation();
  return (
    <>
      <Link to="/" className="sidebar-back">
        {t('nav.backToApp')}
      </Link>
      <nav aria-label={label} className="sidebar-nav">
        <NavGroup label={groupLabel} entries={entries} />
      </nav>
    </>
  );
}

/** Profilmenü als Disclosure: Escape, ein Klick daneben und ein Link darin schließen es. */
function ProfileMenu({ onLogout }: { readonly onLogout: () => void }) {
  const { t } = useTranslation();
  const me = useMe();
  const { open, menuId, boxRef, toggleRef, onKeyDown, onToggle, onMenuClick } = useDisclosure();
  const name = me.data?.name ?? '';
  return (
    <div className="profile" ref={boxRef} onKeyDown={onKeyDown}>
      <button ref={toggleRef} type="button" className="avatar" aria-expanded={open} aria-controls={menuId} onClick={onToggle}>
        {/* Name nur für Screenreader, sichtbar die Initialen (axe label-content-name-mismatch bei aria-label). */}
        <span aria-hidden="true">{initials(name)}</span>
        <span className="sr-only">{t('nav.profile', { name })}</span>
      </button>
      <div id={menuId} className="profile-menu" hidden={!open} onClick={onMenuClick}>
        {name !== '' && <span className="who">{t('nav.signedInAs', { name })}</span>}
        <button type="button" onClick={onLogout}>
          {t('nav.logout')}
        </button>
      </div>
    </div>
  );
}

function RootLayout() {
  const { t } = useTranslation();
  const auth = useAuth();
  const { session } = useServices();
  const navigate = useNavigate();
  const appearance = useAppearance();
  const { nav, slots } = rootRoute.useRouteContext();
  const signedIn = auth.status === 'signedIn';
  const admin = signedIn && auth.role === 'admin';
  const logout = () => {
    void session.logout().then(() => navigate({ to: '/login' }));
  };
  const isShown = (e: NavEntry) => e.visible === 'always' || (e.visible === 'signedIn' && signedIn) || (e.visible === 'admin' && admin);
  const group = (name: LinkEntry['group']) => nav.filter((e): e is LinkEntry => e.group === name && isShown(e));
  const adminEntries = group('admin');
  const matchRoute = useMatchRoute();
  const pathname = useRouterState({ select: (s) => s.location.pathname });
  // Verwaltung trägt ihre eigene Seitenleiste, alle anderen Seiten bleiben frei von Verwaltungslinks.
  const inAdmin = admin && matchRoute({ to: '/admin', fuzzy: true }) !== false;
  const onPlayer = useRouterState({ select: (s) => s.matches.some((m) => noBackdropRoutes.includes(m.routeId)) });
  // Einstellungen ebenso (Vorlage „Benutzer-Einstellungen“): eigene Leiste mit Rückweg, auf den Pfaden ihrer Einträge.
  const settingsEntries = group('settings');
  const inSettings = signedIn && settingsEntries.some((e) => e.paths?.includes(pathname) === true);
  const brand = appearance.data?.serverName?.trim() ?? '';
  const mainEntries = nav.filter((e): e is MainEntry => e.group === 'main');
  const { open: menuOpen, menuId, boxRef, toggleRef, onKeyDown, onToggle, onMenuClick } = useDisclosure();
  return (
    <ItemSlotsContext.Provider value={slots}>
      <a className="skip-link" href="#main">
        {t('nav.skip')}
      </a>
      <div className="app-shell">
        {/* Seitenleiste = Kopf der Seite (banner): Marke und Navigation. Unter 50rem rutscht das Panel über den Inhalt. */}
        <header className="app-sidebar">
          <h1 className="brand">
            <Link to="/">
              <BrandMark />
              {brand === '' ? t('app.name') : brand}
            </Link>
          </h1>
          <div className={menuOpen ? 'sidebar-box open' : 'sidebar-box'} ref={boxRef} onKeyDown={onKeyDown}>
            <button
              ref={toggleRef}
              type="button"
              className="sidebar-toggle"
              aria-expanded={menuOpen}
              aria-controls={menuId}
              onClick={onToggle}
            >
              <MenuIcon />
              <span className="sr-only">{t('nav.menu')}</span>
            </button>
            <div id={menuId} className="sidebar-panel" onClick={onMenuClick}>
              {inAdmin ? (
                <SectionNav label={t('nav.admin')} groupLabel={t('nav.adminGroup')} entries={adminEntries} />
              ) : inSettings ? (
                <SectionNav label={t('nav.accountSettings')} groupLabel={t('nav.settingsGroup')} entries={settingsEntries} />
              ) : (
                <MainNav entries={mainEntries} isShown={isShown} userId={auth.status === 'signedIn' ? auth.userId : undefined} label={t('nav.label')} />
              )}
              <div className="sidebar-foot">
                {group('account').map((entry) => (
                  <entry.Link key={entry.order} />
                ))}
                {admin && !inAdmin && adminEntries.length > 0 && <Link to="/admin">{t('nav.adminButton')}</Link>}
              </div>
            </div>
          </div>
        </header>
        <div className="app-main">
          <div className="app-topbar">
            {slots.header.map((entry) => (
              <entry.Component key={entry.order} />
            ))}
            {signedIn && <ProfileMenu onLogout={logout} />}
          </div>
          <PageBackdropHost auth={auth} suppressed={onPlayer || auth.status === 'signedOut'} />
          <ThemeMusicHost />
          <main id="main" tabIndex={-1}>
            {/* D36: ohne Secure Context (z. B. http://<LAN-IP>) fehlen Web Locks, Zwischenablage und PWA. */}
            {inAdmin && !hasSecureContext() && (
              <p className="banner" role="status">
                {t('banner.insecure')}
              </p>
            )}
            <Outlet />
          </main>
        </div>
        {menuOpen && <div className="sidebar-scrim" aria-hidden="true" />}
      </div>
    </ItemSlotsContext.Provider>
  );
}

export const rootRoute = createRootRouteWithContext<RouterContext>()({ component: RootLayout });
