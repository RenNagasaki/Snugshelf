import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { apiSignInAdmin, createAdmin, expectNoAxeViolations, saved, signIn, signInForToken, submitPastRateLimit } from './helpers';

/**
 * M5 `m5-devices` (D138): device code sign-in through `/link`, the sign-in return target, API keys on `/devices` and
 * revoking another device. Own user `device-owner` (created through the API), so no other spec sees its devices or keys.
 * Projects `<run>-devices` after `<run>-admin` (playwright.config.ts, `web/e2e/CLAUDE.md` "Devices spec").
 */
test.describe.configure({ mode: 'serial' });

const owner = { name: 'device-owner', password: 'device owner password 1' };
const tv = { deviceName: 'Living room TV', platform: 'android-tv', appVersion: '2.0.1' };

let context: BrowserContext | undefined;
let page: Page;
let ownerAuth = '';

interface DeviceCodeStarted {
  deviceCode: string;
  userCode: string;
  verificationUri: string;
  verificationUriComplete: string;
  expiresIn: number;
  interval: number;
}

interface OwnDevice {
  id: string;
  name: string;
  platform: string;
  revokedAt: string | null;
  current: boolean;
}

const inDevicesProject = () => test.info().project.name.endsWith('-devices');

test.beforeEach(() => {
  test.skip(!inDevicesProject(), 'needs the admin of the initial setup (project <run>-devices)');
});

test.beforeAll(async ({ browser }) => {
  if (!inDevicesProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  await createAdmin(context.request, await apiSignInAdmin(context.request), owner.name, owner.password);
  page = await context.newPage();
  ownerAuth = await signInForToken(page, owner.name, owner.password);
});

test.afterAll(async () => {
  await context?.close();
});

async function startDeviceCode(request: APIRequestContext): Promise<DeviceCodeStarted> {
  const response = await request.post('api/v1/auth/device-code', { data: tv });
  expect(response.status(), await response.text()).toBe(200);
  return (await response.json()) as DeviceCodeStarted;
}

/** One poll of the device: 200 -> the token pair, otherwise the problem code. */
async function pollToken(request: APIRequestContext, deviceCode: string): Promise<{ code: string; tokens?: { accessToken: string; userId: string; deviceId: string } }> {
  const response = await request.post('api/v1/auth/device-code/token', { data: { deviceCode } });
  if (response.status() === 200) return { code: 'ok', tokens: (await response.json()) as { accessToken: string; userId: string; deviceId: string } };
  expect(response.status(), await response.text()).toBe(400);
  return { code: ((await response.json()) as { code: string }).code };
}

async function ownDevices(): Promise<OwnDevice[]> {
  const response = await page.request.get('api/v1/users/me/devices', { headers: { authorization: ownerAuth } });
  expect(response.status()).toBe(200);
  return (await response.json()) as OwnDevice[];
}

async function usersMe(request: APIRequestContext, authorization: string) {
  const response = await request.get('api/v1/users/me', { headers: { authorization } });
  return { status: response.status(), body: (await response.json()) as { id?: string; name?: string; code?: string } };
}

test('Device code sign-in: approve on /link, the device polls its tokens', async ({ request, baseURL }) => {
  const started = await startDeviceCode(request);
  expect(started.userCode).toMatch(/^[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$/);
  expect(started.expiresIn).toBe(600);
  expect(started.interval).toBe(5);
  expect(started.verificationUri).toBe(`${String(baseURL)}#/link`);
  expect(started.verificationUriComplete).toBe(`${started.verificationUri}?code=${started.userCode}`);
  expect((await pollToken(request, started.deviceCode)).code).toBe('auth.device_code_pending');
  // A second poll inside `interval` is too fast (RFC 8628 3.5) and does not move the poll time.
  expect((await pollToken(request, started.deviceCode)).code).toBe('auth.device_code_slow_down');

  const lookup = page.waitForResponse((r) => r.url().endsWith('/api/v1/auth/device-code/lookup'));
  await page.goto(`link?code=${started.userCode}`);
  const reported = (await (await lookup).json()) as { ip: string };
  const device = page.getByRole('region', { name: 'Device waiting for approval' });
  await expect(device).toBeVisible();
  await expect(page.getByLabel('Code')).toHaveValue(started.userCode);
  await expect(device.locator('dd')).toContainText([tv.deviceName, tv.platform, tv.appVersion, reported.ip]);
  // Locally the API context connects to the host of baseURL, so the server sees that address (CI: another host).
  if (process.env.E2E_PREFIX_URL === undefined) expect(reported.ip).toBe(new URL(String(baseURL)).hostname);
  await expect(device.getByRole('note')).toHaveText(/Only approve a sign-in you started yourself/);
  await expectNoAxeViolations(page);

  await saved(page, () => device.getByRole('button', { name: 'Approve sign-in' }).click());
  await expect(page.getByText('The device is signed in now. You can go back to it.')).toBeVisible();

  let tokens: { accessToken: string; userId: string; deviceId: string } | undefined;
  await expect
    .poll(
      async () => {
        const answer = await pollToken(request, started.deviceCode);
        tokens = answer.tokens;
        return answer.code;
      },
      { intervals: [started.interval * 1_000 + 500], timeout: 4 * started.interval * 1_000 },
    )
    .toBe('ok');
  if (tokens === undefined) throw new Error('no tokens');
  const me = await usersMe(request, `Bearer ${tokens.accessToken}`);
  expect(me.status).toBe(200);
  expect(me.body.name).toBe(owner.name);
  expect(me.body.id).toBe(tokens.userId);
  // Redeemed exactly once.
  expect((await pollToken(request, started.deviceCode)).code).toBe('auth.device_code_invalid');

  const listed = (await ownDevices()).find((d) => d.id === tokens?.deviceId);
  expect(listed).toMatchObject({ name: tv.deviceName, platform: tv.platform, revokedAt: null, current: false });
});

test('The verification link of the device opens /link with the code', async ({ request }) => {
  const started = await startDeviceCode(request);
  await page.goto(started.verificationUriComplete);
  await expect(page.getByRole('region', { name: 'Device waiting for approval' })).toBeVisible();
  await expect(page.getByLabel('Code')).toHaveValue(started.userCode);
});

test('Signed out, /link?code= returns to /link with the code after sign-in', async ({ browser, request }) => {
  const started = await startDeviceCode(request);
  const signedOut = await browser.newContext({ locale: 'en-US' });
  try {
    const other = await signedOut.newPage();
    await other.goto(`link?code=${started.userCode}`);
    await expect(other.getByRole('button', { name: 'Sign in' })).toBeVisible();
    await expect.poll(() => new URL(other.url()).searchParams.get('redirect')).toBe(`/link?code=${started.userCode}`);

    await other.getByLabel('User name').fill(owner.name);
    await other.getByLabel('Password', { exact: true }).fill(owner.password);
    const device = other.getByRole('region', { name: 'Device waiting for approval' });
    await submitPastRateLimit(other.getByRole('button', { name: 'Sign in' }), device);
    await expect.poll(() => new URL(other.url()).pathname).toMatch(/\/link$/);
    expect(new URL(other.url()).searchParams.get('code')).toBe(started.userCode);
    await expect(other.getByLabel('Code')).toHaveValue(started.userCode);
    await expect(device.locator('dd').first()).toHaveText(tv.deviceName);

    await saved(other, () => device.getByRole('button', { name: 'Deny' }).click());
    await expect(other.getByText('The sign-in was denied. The device is not signed in.')).toBeVisible();
    expect((await pollToken(request, started.deviceCode)).code).toBe('auth.device_code_denied');
  } finally {
    await signedOut.close();
  }
});

test('API key: created once on /devices, works as Bearer, deleted it is invalid', async ({ request }) => {
  const keyName = 'IPTV box';
  await page.goto('devices');
  await page.getByLabel('Key name').fill(keyName);
  await saved(page, () => page.getByRole('button', { name: 'Create API key' }).click());
  const created = page.getByRole('region', { name: 'New API key' });
  const key = await created.getByLabel('API key').inputValue();
  expect(key).toMatch(/^snk1_[A-Za-z0-9_-]{43}$/);
  await expectNoAxeViolations(page);
  await created.getByRole('button', { name: 'Done' }).click();
  await expect(created).toHaveCount(0);
  expect(await page.locator('input').evaluateAll((inputs, shown) => inputs.filter((i) => (i as HTMLInputElement).value === shown).length, key)).toBe(0);
  const row = page.getByRole('row').filter({ has: page.getByRole('cell', { name: keyName, exact: true }) });
  await expect(row.filter({ hasText: 'Valid' })).toHaveCount(1);

  const me = await usersMe(request, `Bearer ${key}`);
  expect(me.status).toBe(200);
  expect(me.body.name).toBe(owner.name);

  await row.getByRole('button', { name: `Delete API key ${keyName}` }).click();
  await saved(page, () => row.getByRole('button', { name: `Delete “${keyName}” now` }).click());
  await expect(page.getByText('No API keys yet.')).toBeVisible();
  await expect(page.getByRole('cell', { name: keyName, exact: true })).toHaveCount(0);

  const after = await usersMe(request, `Bearer ${key}`);
  expect(after.status).toBe(401);
  expect(after.body.code).toBe('auth.api_key_invalid');
});

test('Revoking another device on /devices signs that browser out on its next navigation', async ({ browser }) => {
  const second = await browser.newContext({ locale: 'en-US' });
  try {
    const other = await second.newPage();
    const login = other.waitForResponse((r) => r.url().endsWith('/api/v1/auth/login') && r.status() === 200);
    await signIn(other, owner.name, owner.password);
    const otherDeviceId = ((await (await login).json()) as { deviceId: string }).deviceId;

    // Every WebUI sign-in is named "Snugshelf Web": pick the row by the position of its id in the list the page got.
    const listed = page.waitForResponse((r) => r.url().endsWith('/api/v1/users/me/devices') && r.request().method() === 'GET');
    await page.goto('devices');
    const devices = (await (await listed).json()) as OwnDevice[];
    const index = devices.findIndex((d) => d.id === otherDeviceId);
    expect(index).toBeGreaterThanOrEqual(0);
    const table = page.getByRole('table').first();
    await expect(table.getByRole('row')).toHaveCount(devices.length + 1);
    const row = table.getByRole('row').nth(index + 1);
    await expect(row).not.toContainText('This device');
    await row.getByRole('button', { name: 'Revoke Snugshelf Web' }).click();
    await saved(page, () => row.getByRole('button', { name: 'Revoke “Snugshelf Web” now' }).click());

    await expect.poll(async () => (await ownDevices()).find((d) => d.id === otherDeviceId)?.revokedAt ?? null).not.toBeNull();
    expect((await usersMe(page.request, ownerAuth)).status).toBe(200);

    await other.goto('devices');
    await expect(other.getByText('Your sign-in has ended. Please sign in again.')).toBeVisible();
    await expect(other.getByRole('button', { name: 'Sign in' })).toBeVisible();
    expect(new URL(other.url()).searchParams.get('redirect')).toBe('/devices');
  } finally {
    await second.close();
  }
});
