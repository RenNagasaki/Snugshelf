import AxeBuilder from '@axe-core/playwright';
import { expect, type Locator, type Page } from '@playwright/test';

/** Gemeinsam für onboarding.spec.ts und admin.spec.ts (ein frischer Server je Lauf, Admin aus der Ersteinrichtung). */
export const setupToken = process.env.E2E_SETUP_TOKEN ?? 'e2e-setup-token-0123456789';
export const admin = { name: 'admin', password: 'admin password 1' };

export async function signIn(page: Page, name: string, password: string) {
  await page.goto('login');
  await page.getByLabel('User name').fill(name);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await submitPastRateLimit(page.getByRole('button', { name: 'Sign in' }), page.getByRole('heading', { name: `Welcome, ${name}` }));
}

/**
 * Setup, Login, Einlösen und Passwortwechsel teilen sich je Server und IP das Limit `auth` (10 je Minute, nicht
 * einstellbar, RateLimiting.cs). Die Abläufe beider Dateien kommen zusammen darüber: nach 429 im nächsten Fenster
 * erneut absenden (abgelehnte Requests verbrauchen keine Erlaubnis). Aufrufer brauchen dafür bis zu 90 s.
 */
export async function submitPastRateLimit(button: Locator, done: Locator) {
  await expect(async () => {
    if (!(await done.isVisible())) await button.click();
    await expect(done).toBeVisible({ timeout: 3_000 });
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 90_000 });
}

export async function expectNoAxeViolations(page: Page) {
  const result = await new AxeBuilder({ page }).analyze();
  expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}
