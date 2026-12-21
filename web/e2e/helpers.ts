import AxeBuilder from '@axe-core/playwright';
import { expect, test, type APIRequestContext, type BrowserContext, type Locator, type Page } from '@playwright/test';
import type { components } from '../src/api/schema.gen';
import { tmdbProvider } from '../src/discover/testCatalogueLists';
import { iconButtonProblems, type IconButtonRecord } from '../src/ui/iconButtonProblems';

/** Gemeinsam für onboarding.spec.ts und admin.spec.ts (ein frischer Server je Lauf, Admin aus der Ersteinrichtung). */
export const setupToken = process.env.E2E_SETUP_TOKEN ?? 'e2e-setup-token-0123456789';
export const admin = { name: 'admin', password: 'admin password 1' };

export async function signIn(page: Page, name: string, password: string) {
  await gotoLogin(page);
  await page.getByLabel('User name').fill(name);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await submitPastRateLimit(page.getByRole('button', { name: 'Sign in' }), page.getByRole('heading', { name: `Welcome, ${name}` }));
}

/**
 * Linux WebKit (CI 2026-12-04) once never received the 200 the server sent for the first `login` request of a fresh
 * page and canceled the navigation after 35 s ("Provisional navigation canceled"). Exactly that error is retried once
 * and reported as flaky (annotation plus job log line); every other failure and a second cancel stay red.
 */
async function gotoLogin(page: Page) {
  try {
    await page.goto('login');
  } catch (error) {
    if (!(error instanceof Error) || !error.message.includes('Provisional navigation canceled')) throw error;
    const description = `first navigation to login canceled by the browser, retried once: ${error.message.split('\n')[0] ?? ''}`;
    test.info().annotations.push({ type: 'flaky', description });
    console.warn(`e2e flaky: ${description}`);
    await page.goto('login');
  }
}

/**
 * Setup, Login, Einlösen und Passwortwechsel teilen sich je Server und IP das Limit `auth` (Standard 10 je Minute).
 * serve.mjs und die CI heben es für die E2E an (D69). Läuft ein Server mit dem Standard, kommen die Abläufe darüber:
 * nach 429 im nächsten Fenster erneut absenden (abgelehnte Requests verbrauchen keine Erlaubnis), bis zu 90 s.
 * Nur nach einem 429 erneut absenden: Während der Request läuft, ist der Knopf deaktiviert, ein zweiter Klick wartete
 * dort bis zum Test-Timeout (CI 2026-11-29, ein 20-s-Login wurde so zum roten Test).
 */
export async function submitPastRateLimit(button: Locator, done: Locator) {
  const page = button.page();
  const deadline = Date.now() + 90_000;
  for (;;) {
    const answered = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().includes('/api/v1/'), { timeout: 60_000 });
    await button.click();
    const response = await answered;
    if (response.status() !== 429) break;
    const waitMs = Math.max(1, Number(response.headers()['retry-after'] ?? '5')) * 1_000;
    expect(Date.now() + waitMs, 'Rate-Limit auth nach 90 s noch nicht frei').toBeLessThan(deadline);
    await expect(button).toBeEnabled();
    await page.waitForTimeout(waitMs);
  }
  await expect(done).toBeVisible({ timeout: 60_000 });
}

/** Meldet an und gibt das Bearer-Token zurück, das die WebUI danach sendet (für API-Abfragen wie eine App, ohne zweite Anmeldung). */
export async function signInForToken(page: Page, name: string, password: string): Promise<string> {
  return withBearer(page, () => signIn(page, name, password));
}

/** Führt eine Anmeldung aus (Login, Einlösen) und gibt das erste Bearer-Token zurück, das die WebUI danach sendet. */
export async function withBearer(page: Page, action: () => Promise<void>): Promise<string> {
  const bearer = (headers: Record<string, string | undefined>) => headers.authorization ?? '';
  const authorized = page.waitForRequest((r) => bearer(r.headers()).startsWith('Bearer '));
  await action();
  return bearer((await authorized).headers());
}

/**
 * Führt eine Eingabe aus, die genau einen schreibenden API-Request auslöst (PUT, PATCH, POST, DELETE), und wartet auf
 * seine erfolgreiche Antwort. Nötig vor `page.reload()`, wenn die Anzeige den Stand vorab zeigt (z. B. `useSetItemState`):
 * Ein Reload bricht den laufenden Request ab, der Server verwirft die Änderung dann mit dem Abbruch des Requests.
 * Nacheinander aufrufen, damit jede Antwort zu ihrer Eingabe gehört.
 */
export async function saved(page: Page, action: () => Promise<unknown>) {
  const response = page.waitForResponse((r) => !['GET', 'HEAD'].includes(r.request().method()) && r.url().includes('/api/v1/'));
  await action();
  const done = await response;
  expect(done.ok(), `${done.request().method()} ${done.url()} → ${String(done.status())}`).toBe(true);
}

/** Wartet, bis ein Job `succeeded` ist (`authorization` = `Bearer …` eines Admins). */
export async function waitForJob(api: APIRequestContext, authorization: string, id: string) {
  await expect
    .poll(async () => ((await (await api.get(`api/v1/jobs/${id}`, { headers: { authorization } })).json()) as { state: string }).state, { timeout: 60_000 })
    .toBe('succeeded');
}

export async function expectNoAxeViolations(page: Page) {
  const result = await new AxeBuilder({ page }).analyze();
  expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
  expect(iconButtonProblems(await iconButtonRecords(page))).toEqual([]);
}

/** Every visible `.icon-button` outside `[inert]` and closed dialogs, read for `iconButtonProblems` (D153). */
async function iconButtonRecords(page: Page): Promise<IconButtonRecord[]> {
  return page.evaluate(() =>
    [...document.querySelectorAll<HTMLElement>('.icon-button')]
      .filter((element) => element.closest('[inert]') === null && element.checkVisibility({ visibilityProperty: true }))
      .map((element) => {
        // A file label (`IconFileInput`) is named through the hidden input it opens.
        const named = element instanceof HTMLLabelElement ? element.control : element;
        const label = named?.getAttribute('aria-label') ?? null;
        const hiddenSvgs = element.querySelectorAll('svg[aria-hidden="true"]').length;
        const box = element.getBoundingClientRect();
        const classes = [...element.classList].map((c) => `.${c}`).join('');
        return {
          selector: `${element.tagName.toLowerCase()}${classes}${label === null ? '' : ` "${label}"`}`,
          label,
          tip: element.getAttribute('data-tip'),
          text: element.textContent,
          hiddenSvgs,
          path: element.querySelector('svg[aria-hidden="true"] path')?.getAttribute('d') ?? null,
          width: Math.round(box.width * 100) / 100,
          height: Math.round(box.height * 100) / 100,
        };
      }),
  );
}

/** Meldet den Admin per API an (nach 429 im nächsten Fenster erneut, Limit `auth`) und gibt `Bearer …` zurück. */
export async function apiSignInAdmin(api: APIRequestContext): Promise<string> {
  let authorization = '';
  await expect(async () => {
    const response = await api.post('api/v1/auth/login', { data: { username: admin.name, password: admin.password } });
    expect(response.status()).toBe(200);
    authorization = `Bearer ${((await response.json()) as { accessToken: string }).accessToken}`;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 120_000 });
  return authorization;
}

/** Legt eine Bibliothek an, scannt sie, wartet auf den Job und gibt ihre Id zurück. */
export async function addScannedLibrary(api: APIRequestContext, authorization: string, name: string, type: 'movies' | 'shows', folder: string): Promise<string> {
  const headers = { authorization };
  const created = await api.post('api/v1/libraries', { headers, data: { name, type, folders: [folder] } });
  expect(created.status(), await created.text()).toBe(201);
  const id = ((await created.json()) as { id: string }).id;
  const scan = await api.post(`api/v1/libraries/${id}/scan`, { headers, data: null });
  await waitForJob(api, authorization, ((await scan.json()) as { jobId: string }).jobId);
  return id;
}

/**
 * Legt per API einen weiteren Admin an (Einladung mit Rolle `admin`, Einlösen). Das Limit `api` zählt je User und festem
 * Minutenfenster: Ein eigener Admin hat ein eigenes Kontingent, unabhängig von den Specs davor. Beide Aufrufe warten nach
 * 429 das Fenster ab (Einlösen teilt das Limit `auth`).
 */
export async function createAdmin(api: APIRequestContext, authorization: string, name: string, password: string) {
  await createUser(api, authorization, name, password, 'admin', null);
}

/** Like `createAdmin` for any role; `libraryIds` limits the access (`null` = no library: the invite grants none). */
export async function createUser(api: APIRequestContext, authorization: string, name: string, password: string, role: 'admin' | 'user', libraryIds: readonly string[] | null) {
  let code = '';
  await expect(async () => {
    const invite = await api.post('api/v1/users/invite', { headers: { authorization }, data: { role, isGuest: false, maxAge: null, libraryIds } });
    expect(invite.status(), await invite.text()).toBe(201);
    code = ((await invite.json()) as { code: string }).code;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 90_000 });
  await expect(async () => {
    const redeem = await api.post('api/v1/auth/invite', { data: { code, username: name, password } });
    expect(redeem.status(), await redeem.text()).toBe(201);
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 90_000 });
}

/** Löscht eine Bibliothek und wartet auf den Job `library-delete`. */
export async function removeLibrary(api: APIRequestContext, authorization: string, id: string) {
  const response = await api.delete(`api/v1/libraries/${id}`, { headers: { authorization } });
  if (response.status() === 202) await waitForJob(api, authorization, ((await response.json()) as { jobId: string }).jobId);
}

/** Öffnet das Profilmenü der Kopfzeile (Konto, Über, Abmelden liegen dort, D116). */
export async function openProfileMenu(page: Page) {
  await page.getByRole('button', { name: /^Profile and settings for / }).click();
}

/** Zeigt `nav`, falls die Seite stattdessen `opener` trägt, per Klick darauf. */
async function showNavigation(nav: Locator, opener: Locator) {
  // isVisible wartet nicht: direkt nach einem Neuladen fehlt sonst noch beides.
  await expect(nav.or(opener).first()).toBeVisible();
  if (!(await nav.isVisible())) await opener.click();
}

/** Öffnet eine Bibliothek über die Gruppe „Libraries“ der Seitenleiste (D129). */
export async function openLibrary(page: Page, name: string) {
  const main = page.getByRole('navigation', { name: 'Main navigation' });
  // Verwaltung und Einstellungen tragen eine eigene Leiste ohne Bibliotheken, zurück geht es über „Back to app“ (D129).
  await showNavigation(main, page.getByRole('banner').getByRole('link', { name: 'Back to app' }));
  await main.getByRole('link', { name }).click();
}

/** Opens the Shelf tab (grid with filters) of a library: sidebar link to its Start tab, then the tab bar (D155). */
export async function openShelf(page: Page, name: string) {
  await openLibrary(page, name);
  await page.getByRole('navigation', { name: `Sections of ${name}` }).getByRole('link', { name: 'Shelf', exact: true }).click();
  await expect(page).toHaveURL(/\/library\/[^/?#]+\/shelf(\?|$)/);
}

/** Öffnet eine Admin-Seite über den Knopf „Admin“ der Kopfzeile und die Seitenleiste des Admin-Bereichs (D118). */
export async function openAdmin(page: Page, link: string) {
  const adminNav = page.getByRole('navigation', { name: 'Administration' });
  // In der Verwaltung ersetzt ihre Leiste die übrige Navigation, der Knopf „Admin“ fehlt dort (D129).
  await showNavigation(adminNav, page.getByRole('banner').getByRole('link', { name: 'Admin', exact: true }));
  await adminNav.getByRole('link', { name: link, exact: true }).click();
}

/** Detail page of a user (`/admin/users/$id`) through the users list, the way an admin gets there. */
export async function openUser(page: Page, name: string) {
  await openAdmin(page, 'Users');
  await page.getByRole('table').getByRole('link', { name, exact: true }).click();
  await expect(page.getByRole('heading', { level: 2, name: new RegExp(`^${name}( \\(you\\))?$`) })).toBeVisible();
}

/** Layout-Verschiebungen ohne vorherige Eingabe seit dem Laden des Dokuments (Chromium, `layout-shift`), mit Quellen. */
async function layoutShift(page: Page): Promise<{ sum: number; shifts: string[] }> {
  return page.evaluate(
    () =>
      new Promise<{ sum: number; shifts: string[] }>((resolve) => {
        let sum = 0;
        const shifts: string[] = [];
        const describe = (node: Node | null) => {
          if (!(node instanceof Element)) return node?.nodeName ?? 'null';
          const classes = typeof node.className === 'string' && node.className ? `.${node.className.trim().split(/\s+/).join('.')}` : '';
          return `${node.tagName.toLowerCase()}${classes}`;
        };
        const rect = (r: DOMRectReadOnly) => [r.x, r.y, r.width, r.height].map((v) => String(Math.round(v))).join(',');
        type Source = { node: Node | null; previousRect: DOMRectReadOnly; currentRect: DOMRectReadOnly };
        type Shift = { value: number; hadRecentInput: boolean; startTime: number; sources: Source[] };
        new PerformanceObserver((list) => {
          for (const entry of list.getEntries() as unknown as Shift[]) {
            if (entry.hadRecentInput) continue;
            sum += entry.value;
            const sources = entry.sources.map((s) => `${describe(s.node)} ${rect(s.previousRect)} -> ${rect(s.currentRect)}`);
            shifts.push(`${entry.value.toFixed(3)} @${String(Math.round(entry.startTime))}ms: ${sources.join('; ')}`);
          }
        }).observe({ type: 'layout-shift', buffered: true });
        setTimeout(() => {
          resolve({ sum, shifts });
        }, 500);
      }),
  );
}

/** CLS < 0.1 since the document loaded; on red names every shift with its sources (`E2E_LOG_SHIFTS=1` also on green). */
export async function expectStable(page: Page) {
  const { sum, shifts } = await layoutShift(page);
  if (process.env.E2E_LOG_SHIFTS) console.log(`CLS ${sum.toFixed(3)} ${page.url()}\n  ${shifts.join('\n  ')}`);
  expect(sum, shifts.join('\n')).toBeLessThan(0.1);
}

/** Title of the one entry a stubbed list page holds: named after the list key, so a spec sees which list was asked. */
export const stubTitle = (list: string) => `Stub ${list}`;

/**
 * Discover for specs that need it (D169 (5)): the E2E server has no TMDB key, so no catalogue provider is active and
 * `GET /discover/lists` is empty. Stubs the lists (default: the built-in TMDB lists of the unit tests), every list page
 * (one title per list) and the title GET `GET /discover/{kind}/{catalogueId}`. A spec's own `page.route` wins.
 */
export async function stubCatalogue(target: Page | BrowserContext, lists: components['schemas']['DiscoverListsView'] = { providers: [tmdbProvider] }) {
  await target.route('**/api/v1/discover/lists', (route) => route.fulfill({ json: lists }));
  await target.route(/\/api\/v1\/discover\?/, (route) => {
    const list = new URL(route.request().url()).searchParams.get('list') ?? '';
    const kind = list.endsWith('.movie') ? 'movie' : 'show';
    const entry = { kind, catalogueId: 'tmdb:603', title: stubTitle(list), year: 1999, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false };
    return route.fulfill({ json: { page: 1, totalPages: 1, items: [entry] } });
  });
  await target.route(/\/api\/v1\/discover\/(movie|show)\/[^/?]+(\?.*)?$/, (route) => {
    const [, kind = 'movie', id = ''] = /\/discover\/(movie|show)\/([^/?]+)/.exec(new URL(route.request().url()).pathname) ?? [];
    const rights = {
      canRequest: false, canRequest4K: false, canRequestAdvanced: false, autoApprove: false, autoApprove4K: false, movieQuotaRemaining: null,
      showQuotaRemaining: null, hasDefaultTarget: false, hasDefault4KTarget: false,
    };
    return route.fulfill({
      json: {
        kind, catalogueId: decodeURIComponent(id), title: 'Stub title', year: 1999, overview: null, posterUrl: null, itemId: null, watchlist: false,
        availability: { standard: { state: 'none' }, uhd: { state: 'none' } }, seasons: [], rights, requestable: true,
      },
    });
  });
}
