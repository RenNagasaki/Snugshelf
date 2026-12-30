import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { admin, apiSignInAdmin, expectNoAxeViolations, openAdmin, saved, signIn } from './helpers';

/**
 * Plan `arr-web`: the admin page `/admin/integrations` against the real server. Create a Sonarr instance, call its
 * webhook with the secret and URL the page shows, test the connection, renew the secret, rename and delete.
 * Projects `<run>-integrations` after `<run>-admin` (playwright.config.ts, `web/e2e/CLAUDE.md` "Integrations spec").
 */
test.describe.configure({ mode: 'serial' });

const created = { name: 'E2E Sonarr', apiKey: 'e2e-sonarr-api-key', arrPath: '/tv', localPath: '/media/tv' };
const renamed = 'E2E Sonarr renamed';
// Nothing listens on the discard port, locally or in the app container: the connection test fails as unreachable.
const unreachableUrl = 'http://127.0.0.1:9';

// Minimal `Test` event of Sonarr (shape of tests/fixtures/arr/sonarr-webhook-test.json); the CI runner gets only web/.
const testEvent = {
  eventType: 'Test',
  instanceName: 'Sonarr',
  applicationUrl: '',
  series: { id: 1, title: 'Test Title', path: 'C:\\testpath', tvdbId: 1234, type: 'standard', year: 0 },
  episodes: [{ id: 123, episodeNumber: 1, seasonNumber: 1, title: 'Test title', seriesId: 0, tvdbId: 0 }],
};

let context: BrowserContext | undefined;
let page: Page;
let instanceId = '';
let secret = '';
let webhookUrl = '';

test.beforeAll(async ({ browser }) => {
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async ({ browser }) => {
  await context?.close();
  const cleanup = await browser.newContext({ locale: 'en-US' });
  try {
    const headers = { authorization: await apiSignInAdmin(cleanup.request) };
    const listed = await cleanup.request.get('api/v1/integrations/arr', { headers });
    expect(listed.status(), await listed.text()).toBe(200);
    const own = ((await listed.json()) as { id: string; name: string }[]).filter((i) => [created.name, renamed].includes(i.name));
    for (const instance of own) {
      const removed = await cleanup.request.delete(`api/v1/integrations/arr/${instance.id}`, { headers });
      expect(removed.ok(), `DELETE arr instance ${instance.name}: ${String(removed.status())}`).toBe(true);
    }
  } finally {
    await cleanup.close();
  }
});

async function callWebhook(request: APIRequestContext, password: string) {
  const authorization = `Basic ${Buffer.from(`snugshelf:${password}`).toString('base64')}`;
  return request.post(webhookUrl, { headers: { authorization }, data: testEvent });
}

test('Create: the form passes axe, the webhook panel shows secret and absolute URL that the webhook accepts', async ({ request, baseURL }) => {
  await openAdmin(page, 'Integrations');
  await expect(page.getByRole('heading', { name: 'Integrations', level: 2 })).toBeVisible();
  await page.getByRole('button', { name: 'Add instance' }).click();
  const form = page.getByRole('form', { name: 'New instance' });
  await expect(form).toBeVisible();
  await expectNoAxeViolations(page);

  await expect(form.getByLabel('Kind')).toHaveValue('sonarr');
  await form.getByLabel('Name').fill(created.name);
  await form.getByLabel('URL', { exact: true }).fill(unreachableUrl);
  await form.getByLabel('API key').fill(created.apiKey);
  await form.getByRole('button', { name: 'Add path mapping' }).click();
  await form.getByLabel('*arr path 1').fill(created.arrPath);
  await form.getByLabel('Snugshelf path 1').fill(created.localPath);
  const answer = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/api/v1/integrations/arr'));
  await saved(page, () => form.getByRole('button', { name: 'Save' }).click());
  const body = (await (await answer).json()) as { instance: { id: string }; webhookSecret: string };
  instanceId = body.instance.id;

  await expect(form).toHaveCount(0);
  const panel = page.getByRole('region', { name: `Webhook for ${created.name}` });
  await expect(panel).toBeVisible();
  secret = await panel.getByRole('textbox', { name: 'Webhook secret' }).inputValue();
  webhookUrl = await panel.getByRole('textbox', { name: 'Webhook URL' }).inputValue();
  expect(secret).toBe(body.webhookSecret);
  expect(webhookUrl).toBe(new URL(`api/v1/hooks/arr/${instanceId}`, String(baseURL)).href);
  const card = page.getByRole('article', { name: created.name, exact: true });
  await expect(card).toContainText(unreachableUrl);
  await expect(card).toContainText('Sonarr');
  await expect(card).toContainText('No request target');
  await expectNoAxeViolations(page);

  const accepted = await callWebhook(request, secret);
  expect(accepted.status(), await accepted.text()).toBe(200);
  expect(await accepted.json()).toEqual({ eventType: 'Test', folders: 0, ignored: 0 });
});

test('Test connection: an unreachable instance shows the error, the result passes axe', async () => {
  await page.getByRole('button', { name: `Test connection: ${created.name}`, exact: true }).click();
  const result = page.getByRole('alert').filter({ hasText: 'The *arr instance cannot be reached.' });
  await expect(result).toBeVisible({ timeout: 30_000 });
  await expect(page.getByRole('button', { name: `Test connection: ${created.name}`, exact: true })).toBeEnabled();
  await expectNoAxeViolations(page);
});

test('Renew secret: the old secret is rejected, the new one accepted', async ({ request }) => {
  await page.getByRole('button', { name: `Renew secret: ${created.name}`, exact: true }).click();
  await expect(page.getByText('The old webhook secret stops working at once.')).toBeVisible();
  await saved(page, () => page.getByRole('button', { name: `Renew secret of ${created.name}`, exact: true }).click());
  const field = page.getByRole('region', { name: `Webhook for ${created.name}` }).getByRole('textbox', { name: 'Webhook secret' });
  await expect(field).not.toHaveValue(secret);
  const renewed = await field.inputValue();
  expect(renewed).not.toBe('');

  // The only wrong-secret call of the spec: failures are throttled per address (3 free).
  const rejected = await callWebhook(request, secret);
  expect(rejected.status()).toBe(401);
  expect(((await rejected.json()) as { code: string }).code).toBe('arr.webhook_unauthorized');
  const accepted = await callWebhook(request, renewed);
  expect(accepted.status(), await accepted.text()).toBe(200);
});

test('Edit: rename with an empty API key field keeps the instance and its mapping', async () => {
  await page.getByRole('button', { name: `Edit: ${created.name}`, exact: true }).click();
  const form = page.getByRole('form', { name: `Edit ${created.name}` });
  await expect(form).toBeVisible();
  await expect(form.getByLabel('Kind')).toBeDisabled();
  await expect(form.getByLabel('API key')).toHaveValue('');
  await expect(form.getByLabel('*arr path 1')).toHaveValue(created.arrPath);
  await expect(form.getByLabel('Snugshelf path 1')).toHaveValue(created.localPath);
  await form.getByLabel('Name').fill(renamed);
  await saved(page, () => form.getByRole('button', { name: 'Save' }).click());
  await expect(page.getByText(`\u201c${renamed}\u201d saved.`)).toBeVisible();

  await page.reload();
  await expect(page.getByRole('article', { name: renamed, exact: true })).toBeVisible();
  await expect(page.getByRole('article', { name: created.name, exact: true })).toHaveCount(0);
  await expect(page.getByRole('region', { name: /^Webhook for / })).toHaveCount(0);
  await page.getByRole('button', { name: `Edit: ${renamed}`, exact: true }).click();
  const again = page.getByRole('form', { name: `Edit ${renamed}` });
  await expect(again.getByLabel('*arr path 1')).toHaveValue(created.arrPath);
  await expect(again.getByLabel('URL', { exact: true })).toHaveValue(unreachableUrl);
  await again.getByRole('button', { name: 'Cancel' }).click();
});

test('Addon off: the page says so without an error and offers no new instance', async () => {
  const list = '**/api/v1/integrations/arr';
  await page.route(list, (route) =>
    route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'addon.not_found', title: 'Not Found' }) }),
  );
  await page.reload();
  await expect(page.getByText('The addon for Sonarr and Radarr is disabled or missing.')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Add instance' })).toHaveCount(0);
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expectNoAxeViolations(page);
  await page.unroute(list);
  await page.reload();
  await expect(page.getByRole('article', { name: renamed, exact: true })).toBeVisible();
});

test('Delete: confirmed, the card is gone after a reload', async () => {
  await page.getByRole('button', { name: `Delete: ${renamed}`, exact: true }).click();
  await saved(page, () => page.getByRole('button', { name: `Delete ${renamed} for good`, exact: true }).click());
  await expect(page.getByRole('article', { name: renamed, exact: true })).toHaveCount(0);
  const listed = page.waitForResponse((r) => r.request().method() === 'GET' && r.url().endsWith('/api/v1/integrations/arr'));
  await page.reload();
  const instances = (await (await listed).json()) as { id: string }[];
  expect(instances.map((i) => i.id)).not.toContain(instanceId);
  await expect(page.getByRole('button', { name: 'Add instance' })).toBeVisible();
  await expect(page.getByRole('article', { name: renamed, exact: true })).toHaveCount(0);
});
