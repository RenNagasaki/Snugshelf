import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signInForToken } from './helpers';

/**
 * M3 Welle 1 (Plan `m3-direct`): Spurwahl-Präferenzen auf `/account` (Audio- und Untertitelsprache, Untertitelmodus,
 * höchste Qualität über `PUT /users/me`). Braucht den Admin aus onboarding.spec.ts, läuft deshalb in `<lauf>-items`
 * nach der Ersteinrichtung (playwright.config.ts, H-8). Eine Anmeldung für die ganze Datei (Limit `auth`).
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht den Admin aus der Ersteinrichtung (Projekt <lauf>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context?.close();
});

/** `playbackPrefs` aus `GET /users/me` ohne leere Felder. */
async function ownPrefs(): Promise<Record<string, unknown>> {
  const response = await page.request.get('api/v1/users/me', { headers: { authorization } });
  expect(response.ok()).toBe(true);
  const prefs = ((await response.json()) as { playbackPrefs?: Record<string, unknown> | null }).playbackPrefs ?? {};
  return Object.fromEntries(Object.entries(prefs).filter(([, value]) => value !== null));
}

test('Spurwahl-Präferenzen speichern und wieder laden', async () => {
  await page.goto('account');
  const form = page.locator('form', { has: page.getByRole('heading', { name: 'Playback' }) });
  await expect(form).toBeVisible();
  const audio = form.getByLabel('Audio language');
  // Die Sprachliste kommt aus GET /playback/languages, Namen über Intl.DisplayNames.
  await expect(audio.locator('option', { hasText: 'German' })).toHaveCount(1);
  await expect(form.getByLabel('Subtitles')).toHaveValue('forced');
  await expectNoAxeViolations(page);

  await audio.selectOption({ label: 'German' });
  await form.getByLabel('Subtitles').selectOption({ label: 'Always' });
  await form.getByLabel('Subtitle language').selectOption({ label: 'English' });
  await form.getByLabel('Maximum quality').selectOption({ label: '720p' });
  await form.getByRole('button', { name: 'Save playback settings' }).click();
  await expect(form.getByRole('status')).toHaveText('Playback settings saved.');
  await expect.poll(ownPrefs).toEqual({ audioLang: 'ger', subtitleMode: 'always', subtitleLang: 'eng', maxQuality: '720p' });

  await page.reload();
  await expect(form.getByLabel('Audio language')).toHaveValue('ger');
  await expect(form.getByLabel('Subtitles')).toHaveValue('always');
  await expect(form.getByLabel('Subtitle language')).toHaveValue('eng');
  await expect(form.getByLabel('Maximum quality')).toHaveValue('720p');
  await expectNoAxeViolations(page);

  // Zurück auf Standard, damit andere Abläufe des Admins ohne Präferenzen bleiben.
  await form.getByLabel('Audio language').selectOption({ label: 'Original' });
  await form.getByLabel('Subtitles').selectOption({ value: 'forced' });
  await form.getByLabel('Subtitle language').selectOption({ value: '' });
  await form.getByLabel('Maximum quality').selectOption({ value: 'original' });
  await form.getByRole('button', { name: 'Save playback settings' }).click();
  await expect.poll(ownPrefs).toEqual({ subtitleMode: 'forced' });
});
