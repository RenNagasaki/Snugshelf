import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn } from './helpers';

/**
 * M2 Welle 2 (Plan `m2-metadata-editor`): Admin bearbeitet Titel und Genre über die Detailseite, löst eine Sperre, ein
 * zweiter Client ändert das Item dazwischen (409-Hinweis, neu laden), ein User sieht den Knopf nicht. Nimmt den Film
 * „Nonexistent Snugshelf Test Film“ aus admin.spec.ts, nicht „Big Buck Bunny“: dessen Titel prüfen die anderen Specs
 * der Projekte `<lauf>-items`, die parallel laufen. Ohne diese Projekte überspringt die Datei sich selbst.
 */
test.describe.configure({ mode: 'serial' });

const bob = { name: 'bob', password: 'bob password 1' };
const edited = 'Edited Snugshelf Test Film';

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';
let id = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht die Daten aus admin.spec.ts (Projekt <lauf>-items)');
});

/** Meldet an und gibt das Bearer-Token zurück, das die WebUI danach sendet (für API-Abfragen wie eine App). */
async function signInForToken(target: Page, name: string, password: string): Promise<string> {
  const bearer = (headers: Record<string, string | undefined>) => headers.authorization ?? '';
  const authorized = target.waitForRequest((r) => bearer(r.headers()).startsWith('Bearer '));
  await signIn(target, name, password);
  return bearer((await authorized).headers());
}

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  // Eine Anmeldung je Rolle (Limit `auth`).
  authorization = await signInForToken(page, admin.name, admin.password);
  const response = await page.request.get('api/v1/items?kind=movie', { headers: { authorization } });
  expect(response.ok()).toBe(true);
  const body = (await response.json()) as { items: { id: string; title: string }[] };
  const found = body.items.find((i) => i.title.startsWith('Nonexistent Snugshelf Test Film') || i.title === edited);
  expect(found, 'Testfilm fehlt in GET /items').toBeDefined();
  id = found?.id ?? '';
});

test.afterAll(async () => {
  await context?.close();
});

async function item(): Promise<{ title: string; genres: string[]; lockedFields: string[]; version: number }> {
  const response = await page.request.get(`api/v1/items/${id}`, { headers: { authorization } });
  expect(response.ok()).toBe(true);
  return (await response.json()) as { title: string; genres: string[]; lockedFields: string[]; version: number };
}

test('Admin ändert Titel und Genre auf der Detailseite und löst die Sperre', async () => {
  await page.goto(`item/${id}`);
  await page.getByRole('button', { name: 'Edit metadata' }).click();
  const dialog = page.getByRole('dialog', { name: /^Edit metadata: / });
  await expect(dialog).toBeVisible();
  await expectNoAxeViolations(page);

  await dialog.getByRole('textbox', { name: 'Title', exact: true }).fill(edited);
  await dialog.getByRole('textbox', { name: 'Genres', exact: true }).fill('E2E Genre');
  await dialog.getByRole('button', { name: 'Add to Genres' }).click();
  await expect(dialog.getByRole('button', { name: 'Remove E2E Genre' })).toBeVisible();
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByRole('heading', { name: edited })).toBeVisible();
  await expect(page.getByText('E2E Genre')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Edit metadata' })).toBeFocused();

  const saved = await item();
  expect(saved.title).toBe(edited);
  expect(saved.genres).toContain('E2E Genre');
  expect(saved.lockedFields).toEqual(expect.arrayContaining(['title', 'genres']));

  // Sperre lösen: Schloss am Feld, danach frei (der Titel bleibt bis zum nächsten Refresh).
  await page.getByRole('button', { name: 'Edit metadata' }).click();
  await expect(dialog.getByText('Locked.').first()).toBeVisible();
  await dialog.getByRole('button', { name: 'Unlock Title' }).click();
  await expect(dialog.getByText('Will be unlocked on save.')).toBeVisible();
  await expectNoAxeViolations(page);
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  expect((await item()).lockedFields).not.toContain('title');
});

test('Konflikt: ein zweiter Client ändert das Item, Hinweis und neu laden', async () => {
  await page.goto(`item/${id}`);
  await page.getByRole('button', { name: 'Edit metadata' }).click();
  const dialog = page.getByRole('dialog', { name: /^Edit metadata: / });
  await expect(dialog).toBeVisible();

  // Zweiter Client (eine App mit demselben Admin) ändert die Zusammenfassung, während der Dialog offen ist.
  const other = await page.request.patch(`api/v1/items/${id}`, { headers: { authorization }, data: { summary: 'Changed by another client.' } });
  expect(other.ok()).toBe(true);

  await dialog.getByRole('textbox', { name: 'Content rating', exact: true }).fill('PG');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog.getByText('The item was changed in the meantime.', { exact: false })).toBeVisible();
  await expectNoAxeViolations(page);
  await dialog.getByRole('button', { name: 'Reload' }).click();
  await expect(dialog.getByRole('button', { name: 'Reload' })).toHaveCount(0);
  await expect(dialog.getByRole('textbox', { name: 'Content rating', exact: true })).toHaveValue('PG');
  await expect(dialog.getByRole('textbox', { name: 'Summary', exact: true })).toHaveValue('Changed by another client.');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeHidden();
  const saved = (await item()) as { contentRating?: string; summary?: string };
  expect(saved.contentRating).toBe('PG');
  expect(saved.summary).toBe('Changed by another client.');
});

test('Ein User sieht den Knopf nicht', async ({ browser }) => {
  test.setTimeout(150_000);
  const userContext = await browser.newContext({ locale: 'en-US' });
  try {
    const userPage = await userContext.newPage();
    const userAuthorization = await signInForToken(userPage, bob.name, bob.password);
    await userPage.goto(`item/${id}`);
    // Die Altersfreigabe von bob ändert item-state.spec.ts parallel kurz: dann ist der Film verborgen (Fehlertext).
    await expect(userPage.getByRole('heading', { name: edited }).or(userPage.getByRole('alert'))).toBeVisible();
    await expect(userPage.getByRole('button', { name: 'Edit metadata' })).toHaveCount(0);
    const patch = await userPage.request.patch(`api/v1/items/${id}`, { headers: { authorization: userAuthorization }, data: { title: 'Theirs' } });
    expect(patch.status()).toBe(403);
  } finally {
    await userContext.close();
  }
});
