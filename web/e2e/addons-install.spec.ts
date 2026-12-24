import { expect, test, type BrowserContext, type Page, type Route } from '@playwright/test';
import { committed, inspection, refusalBody, unknownFingerprint, validSha256 } from '../src/addons/install/testInstall';
import { admin, expectNoAxeViolations, openAdmin, signIn } from './helpers';

/**
 * Install dialog of the admin page Addons (WP 16) against `page.route` stubs of the addon API: the CI e2e job runs the
 * image without packages or repositories. A signed package is checked and installed, an unsigned one needs the
 * checkbox, a hash mismatch shows the refusal with the server detail. Runs in the projects
 * `<run>-addons` after the base projects and changes nothing on the server.
 */
test.describe.configure({ mode: 'serial' });

const packageUrl = 'https://example.org/books-1.4.0.snugaddon';
const mismatchDetail = 'The package has the SHA-256 d4d4, not the expected one.';
let context: BrowserContext;
let page: Page;
let inspectAnswer: { status: number; body: unknown } = { status: 200, body: inspection() };
let writes: { path: string; body: unknown }[] = [];

const answer = (route: Route, status: number, body: unknown) =>
  route.fulfill({ status, contentType: status < 400 ? 'application/json' : 'application/problem+json', body: JSON.stringify(body) });

async function stubAddonApi(target: BrowserContext) {
  await target.route('**/api/v1/addons', (route) => answer(route, 200, { restartAllowed: false, restartPending: false, addons: [] }));
  await target.route('**/api/v1/addons/repositories', (route) => answer(route, 200, []));
  await target.route('**/api/v1/addons/keys', (route) => answer(route, 200, []));
  await target.route('**/api/v1/addons/install/inspect', (route) => {
    writes.push({ path: 'install/inspect', body: route.request().postDataJSON() });
    return answer(route, inspectAnswer.status, inspectAnswer.body);
  });
  await target.route('**/api/v1/addons/install', (route) => {
    const body = route.request().postDataJSON() as { confirmUnsigned: boolean };
    writes.push({ path: 'install', body });
    return answer(route, 200, committed(body.confirmUnsigned ? { trust: 'unsigned', keyFingerprint: null } : {}));
  });
}

async function checkPackage() {
  await page.getByRole('button', { name: 'Install addon' }).click();
  const dialog = page.getByRole('dialog', { name: 'Install addon' });
  await dialog.getByLabel('Package URL (https)').fill(packageUrl);
  await dialog.getByLabel('SHA-256 of the package').fill(validSha256);
  await dialog.getByRole('button', { name: 'Check package' }).click();
  return dialog;
}

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(180_000);
  const api = await playwright.request.newContext({ baseURL });
  // The initial setup is done by onboarding.spec.ts in the same run: wait for the admin.
  await expect
    .poll(async () => ((await (await api.get('api/v1/system/info')).json()) as { setupRequired: boolean }).setupRequired, { timeout: 120_000 })
    .toBe(false);
  await api.dispose();
  context = await browser.newContext({ locale: 'en-US' });
  await stubAddonApi(context);
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
  await openAdmin(page, 'Addons');
  await expect(page.getByRole('heading', { name: 'Addons', level: 2 })).toBeVisible();
});

test.afterAll(async () => {
  await context.close();
});

test.beforeEach(() => {
  writes = [];
});

test('inspects and installs a signed package from a URL', async () => {
  inspectAnswer = { status: 200, body: inspection() };
  await checkPackage();
  const review = page.getByRole('dialog', { name: 'Install Books 1.4.0' });
  await expect(review.getByText(/runs with the full rights of the server/)).toBeVisible();
  await expect(review.getByText('Signed by Example key')).toBeVisible();
  await expect(review.getByText('Example Publisher')).toBeVisible();
  await expect(review.getByRole('checkbox')).toHaveCount(0);
  await expectNoAxeViolations(page);

  await review.getByLabel('Your password').fill(admin.password);
  await review.getByRole('button', { name: 'Install' }).click();
  const done = page.getByRole('dialog', { name: 'Books installed' });
  await expect(done.getByText('Books 1.4.0 loads at the next start.')).toBeVisible();
  await done.getByRole('button', { name: 'Close' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  expect(writes).toEqual([
    { path: 'install/inspect', body: { url: packageUrl, sha256: validSha256, repositoryId: null, addonId: null, version: null } },
    { path: 'install', body: { token: 'tok-1', confirmUnsigned: false, password: admin.password } },
  ]);
});

test('an unsigned package installs only after the explicit checkbox', async () => {
  inspectAnswer = { status: 200, body: inspection({ trust: 'unsigned', keyFingerprint: unknownFingerprint, keyName: null, token: 'tok-2' }) };
  await checkPackage();
  const review = page.getByRole('dialog', { name: 'Install Books 1.4.0' });
  await expect(review.getByText(`Signed by an unknown key ${unknownFingerprint}`)).toBeVisible();
  await review.getByLabel('Your password').fill(admin.password);
  const install = review.getByRole('button', { name: 'Install' });
  await expect(install).toBeDisabled();
  await review.getByRole('checkbox', { name: /I trust its publisher and install it unsigned/ }).check();
  await expect(install).toBeEnabled();
  await expectNoAxeViolations(page);
  await install.click();
  const done = page.getByRole('dialog', { name: 'Books installed' });
  await expect(done.getByText('Books 1.4.0 loads at the next start.')).toBeVisible();
  await done.getByRole('button', { name: 'Close' }).click();
  expect(writes.at(-1)).toEqual({ path: 'install', body: { token: 'tok-2', confirmUnsigned: true, password: admin.password } });
});

test('a hash mismatch refusal shows the server detail and installs nothing', async () => {
  inspectAnswer = { status: 400, body: refusalBody(400, 'addon.hash_mismatch', mismatchDetail) };
  const dialog = await checkPackage();
  await expect(dialog.getByText('The package does not match its SHA-256 hash.')).toBeVisible();
  await expect(dialog.getByText(mismatchDetail)).toBeVisible();
  await expect(dialog.getByLabel('Package URL (https)')).toHaveValue(packageUrl);
  await expectNoAxeViolations(page);
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  expect(writes.map((w) => w.path)).toEqual(['install/inspect']);
});
