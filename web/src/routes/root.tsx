import { createRootRouteWithContext, Link, Outlet, useMatchRoute, useNavigate } from '@tanstack/react-router';
import { useEffect, useId, useRef, useState, type ComponentType } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth, useServices } from '../app/context';
import { ItemSlotsContext, type CollectedSlots } from '../item/slots';
import { hasSecureContext } from '../platform/secure';
import { useAppearance } from '../ui/appearance';
import { graphemes } from '../ui/format';
import { useMe } from '../ui/me';
import { ThemeMusicHost } from '../ui/ThemeMusic';

/**
 * Eintrag der Navigation, den ein Bereich beiträgt (`routes/<bereich>.tsx` › `nav`). `order` legt die Reihenfolge
 * fest (Lücken lassen), `visible` die Sichtbarkeit, `group` den Ort: `main` die Pille in der Kopfzeile, `admin` die
 * Seitenleiste des Admin-Bereichs (nur unter `/admin`, erreichbar über den Knopf „Admin“ der Kopfzeile), `account` das
 * Profilmenü (abgemeldet als Link rechts). `Link` rendert den Link samt
 * übersetztem Text (auch mehrere, z. B. je Bibliothek).
 */
export interface NavEntry {
  readonly order: number;
  readonly group: 'main' | 'admin' | 'account';
  readonly visible: 'always' | 'signedIn' | 'admin';
  readonly Link: ComponentType;
}

export interface RouterContext {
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

/** Profilmenü als Disclosure: Escape, ein Klick daneben und ein Link darin schließen es. */
function ProfileMenu({ entries, onLogout }: { readonly entries: readonly NavEntry[]; readonly onLogout: () => void }) {
  const { t } = useTranslation();
  const me = useMe();
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const menuId = useId();
  useEffect(() => {
    if (!open) return;
    const outside = (event: PointerEvent) => {
      if (event.target instanceof Node && box.current?.contains(event.target) !== true) setOpen(false);
    };
    document.addEventListener('pointerdown', outside);
    return () => {
      document.removeEventListener('pointerdown', outside);
    };
  }, [open]);
  const name = me.data?.name ?? '';
  return (
    <div
      className="profile"
      ref={box}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && open) {
          setOpen(false);
          toggle.current?.focus();
        }
      }}
    >
      <button
        ref={toggle}
        type="button"
        className="avatar"
        aria-expanded={open}
        aria-controls={menuId}
        onClick={() => {
          setOpen((v) => !v);
        }}
      >
        {/* Name nur für Screenreader, sichtbar die Initialen (axe label-content-name-mismatch bei aria-label). */}
        <span aria-hidden="true">{initials(name)}</span>
        <span className="sr-only">{t('nav.profile', { name })}</span>
      </button>
      {/* Ein Link im Menü führt weg: Menü zu (Klick bubbelt vom Link herauf). */}
      <div
        id={menuId}
        className="profile-menu"
        hidden={!open}
        onClick={(event) => {
          if (event.target instanceof Element && event.target.closest('a') !== null) setOpen(false);
        }}
      >
        {name !== '' && <span className="who">{t('nav.signedInAs', { name })}</span>}
        {entries.map((entry) => (
          <entry.Link key={entry.order} />
        ))}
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
  const shown = nav.filter((e) => e.visible === 'always' || (e.visible === 'signedIn' && signedIn) || (e.visible === 'admin' && admin));
  const group = (name: NavEntry['group']) => shown.filter((e) => e.group === name);
  const main = group('main');
  const adminEntries = group('admin');
  const matchRoute = useMatchRoute();
  // Admin-Seiten tragen die Seitenleiste, alle anderen Seiten bleiben frei von Verwaltung.
  const inAdmin = admin && matchRoute({ to: '/admin', fuzzy: true }) !== false;
  const brand = appearance.data?.serverName?.trim() ?? '';
  return (
    <ItemSlotsContext.Provider value={slots}>
      <a className="skip-link" href="#main">
        {t('nav.skip')}
      </a>
      <header className="top">
        <h1 className="brand">
          <Link to="/">
            <BrandMark />
            {brand === '' ? t('app.name') : brand}
          </Link>
        </h1>
        {main.length > 0 && (
          <nav aria-label={t('nav.label')} className="pill-nav main-nav">
            {main.map((entry) => (
              <entry.Link key={entry.order} />
            ))}
          </nav>
        )}
        <div className="top-tools">
          {slots.header.map((entry) => (
            <entry.Component key={entry.order} />
          ))}
          {admin && adminEntries.length > 0 && (
            <Link to="/admin" className="button admin-button">
              {t('nav.adminButton')}
            </Link>
          )}
          {signedIn ? (
            <ProfileMenu entries={group('account')} onLogout={logout} />
          ) : (
            group('account').map((entry) => <entry.Link key={entry.order} />)
          )}
        </div>
      </header>
      <ThemeMusicHost />
      <main id="main" tabIndex={-1}>
        {inAdmin ? (
          <div className="admin-layout">
            <nav aria-label={t('nav.admin')} className="admin-side">
              {adminEntries.map((entry) => (
                <entry.Link key={entry.order} />
              ))}
            </nav>
            <div className="admin-content">
              {/* D36: ohne Secure Context (z. B. http://<LAN-IP>) fehlen Web Locks, Zwischenablage und PWA. */}
              {!hasSecureContext() && (
                <p className="banner" role="status">
                  {t('banner.insecure')}
                </p>
              )}
              <Outlet />
            </div>
          </div>
        ) : (
          <Outlet />
        )}
      </main>
    </ItemSlotsContext.Provider>
  );
}

export const rootRoute = createRootRouteWithContext<RouterContext>()({ component: RootLayout });
