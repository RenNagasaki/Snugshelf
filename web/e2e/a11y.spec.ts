import { expect, test, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn } from './helpers';

/**
 * Ausstiegskriterium M2 (WCAG 2.2 AA als Grundlage): axe über jede Seite der WebUI, auch die, die kein Ablauf-Spec
 * prüft (Über, Hinweise, Konto, Codes). Die Abläufe prüfen ihre Seiten im jeweiligen Zustand selbst (Dialoge, Raster,
 * Detailseiten). Läuft in den Projekten `<lauf>-items` (Admin aus admin.spec.ts, eine Anmeldung, Limit `auth`).
 */
test.describe.configure({ mode: 'serial' });

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht den Admin aus admin.spec.ts (Projekt <lauf>-items)');
});

async function expectPage(page: Page, path: string) {
  await page.goto(path);
  await expect(page.locator('main h2').first()).toBeVisible();
  await expectNoAxeViolations(page);
}

test('Seiten ohne Anmeldung', async ({ browser }) => {
  const context = await browser.newContext({ locale: 'en-US' });
  try {
    const page = await context.newPage();
    for (const path of ['login', 'code', 'reset', 'invite', 'about']) await expectPage(page, path);
  } finally {
    await context.close();
  }
});

test('Seiten des Admins', async ({ browser }) => {
  test.setTimeout(150_000);
  const context = await browser.newContext({ locale: 'en-US' });
  try {
    const page = await context.newPage();
    await signIn(page, admin.name, admin.password);
    for (const path of ['', 'account', 'about', 'search', 'watchlist', 'favorites', 'discover', 'admin/libraries', 'admin/jobs', 'admin/unmatched', 'admin/users', 'admin/notices', 'admin', 'admin/import', 'admin/appearance', 'admin/settings']) {
      await expectPage(page, path);
    }
  } finally {
    await context.close();
  }
});
