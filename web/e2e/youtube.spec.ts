import { expect, test, type BrowserContext, type Page, type Route } from '@playwright/test';
import { admin, apiSignInAdmin, expectNoAxeViolations, openAdmin, removeLibrary, signIn } from './helpers';

/**
 * YouTube per user (plan Feedback J T1, D164) against the real server: a real `youtube` library, so the CSP it serves
 * allows the youtube-nocookie frame and the video and channel image hosts, and the real account page with the real
 * consent URL. The server never reaches Google here: the browser stubs Google's consent page, the library answers of
 * a linked account, the images and the embedded player, which speaks the postMessage protocol of the IFrame API.
 * Needs only the admin of the initial setup.
 */
test.describe.configure({ mode: 'serial' });

const libraryName = 'E2E YouTube';
const channelId = 'UCe2eeeeeeeeeeeeeeeeeeee';
const firstVideo = 'E2Evideo001';
const nextVideo = 'E2Evideo002';

// One transparent pixel.
const pixel = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=', 'base64');

// The stubbed player answers the handshake like the real one: the first video plays to its end, any other plays on.
const playerStub = `<!doctype html><html><body><p>Stub player</p><script>
window.addEventListener('message', function (event) {
  var message = JSON.parse(event.data);
  if (message.event !== 'listening') return;
  var ends = location.pathname.indexOf('${firstVideo}') >= 0;
  parent.postMessage(JSON.stringify({ event: 'onReady', id: message.id, channel: 'widget' }), '*');
  parent.postMessage(JSON.stringify({ event: 'infoDelivery', id: message.id, channel: 'widget', info: { currentTime: ends ? 99 : 3, duration: 100, playerState: 1 } }), '*');
  if (ends) parent.postMessage(JSON.stringify({ event: 'onStateChange', id: message.id, channel: 'widget', info: 0 }), '*');
});
</script></body></html>`;

let context: BrowserContext | undefined;
let page: Page;
let libraryId = '';
let bell = true;
const states: unknown[] = [];
const bells: unknown[] = [];
const blocked: string[] = [];

const video = (videoId: string, title: string) => ({
  videoId,
  title,
  channelId,
  channelTitle: 'E2E Werkstatt',
  publishedAt: '2026-12-10T12:00:00Z',
  thumbUrl: `https://i.ytimg.com/vi/${videoId}/hqdefault.jpg`,
  watched: false,
  positionSeconds: null,
});
const subscription = () => ({ channelId, title: 'E2E Werkstatt', thumbUrl: `https://yt3.ggpht.com/${channelId}=s800`, bell });

const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

async function stubLinkedLibrary(target: Page) {
  const base = `**/api/v1/youtube/libraries/${libraryId}`;
  await target.route(base, (route) =>
    json(route, { libraryId, name: libraryName, linkAvailable: true, state: 'active', reason: null, channelTitle: 'E2E Konto' }),
  );
  await target.route(`${base}/channels`, (route) => json(route, { items: [subscription()], truncated: false }));
  await target.route(`${base}/channels/${channelId}/bell`, async (route) => {
    const body = route.request().postDataJSON() as { on: boolean };
    bells.push(body);
    bell = body.on;
    await json(route, subscription());
  });
  await target.route(`${base}/videos?*`, (route) =>
    json(route, { items: [video(firstVideo, 'Regal bauen'), video(nextVideo, 'Regal streichen')], nextBefore: null, partial: false }),
  );
  await target.route(`${base}/playlists`, (route) => json(route, { items: [], truncated: false }));
  await target.route(`${base}/videos/${firstVideo}?*`, (route) => json(route, video(firstVideo, 'Regal bauen')));
  await target.route(`${base}/videos/${nextVideo}?*`, (route) => json(route, video(nextVideo, 'Regal streichen')));
  await target.route(`${base}/videos/${firstVideo}/next?*`, (route) => json(route, video(nextVideo, 'Regal streichen')));
  await target.route(`${base}/videos/*/state`, async (route) => {
    states.push(route.request().postDataJSON());
    await json(route, { videoId: firstVideo, watched: true, positionSeconds: 99 });
  });
  await target.route('https://i.ytimg.com/**', (route) => route.fulfill({ status: 200, contentType: 'image/png', body: pixel }));
  await target.route('https://yt3.ggpht.com/**', (route) => route.fulfill({ status: 200, contentType: 'image/png', body: pixel }));
  await target.route('https://www.youtube-nocookie.com/embed/**', (route) => route.fulfill({ status: 200, contentType: 'text/html', body: playerStub }));
}

test.beforeAll(async ({ browser }) => {
  context = await browser.newContext({ locale: 'en-US' });
  const headers = { authorization: await apiSignInAdmin(context.request) };
  const created = await context.request.post('api/v1/libraries', { headers, data: { name: libraryName, type: 'youtube', folders: [] } });
  expect(created.status(), await created.text()).toBe(201);
  libraryId = ((await created.json()) as { id: string }).id;
  page = await context.newPage();
  page.on('console', (message) => {
    if (/Content Security Policy/iu.test(message.text())) blocked.push(message.text());
  });
  await page.route('https://accounts.google.com/**', (route) => route.fulfill({ status: 200, contentType: 'text/html', body: '<!doctype html><title>Google</title><p>Stub consent</p>' }));
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async ({ browser }) => {
  await context?.close();
  const cleanup = await browser.newContext({ locale: 'en-US' });
  try {
    const authorization = await apiSignInAdmin(cleanup.request);
    if (libraryId !== '') await removeLibrary(cleanup.request, authorization, libraryId);
    const reset = await cleanup.request.put('api/v1/youtube/settings', { headers: { authorization }, data: { clientId: '', clientSecret: '' } });
    expect(reset.status(), await reset.text()).toBe(200);
  } finally {
    await cleanup.close();
  }
});

test('Without a client: the library page names the admin and offers no link', async () => {
  await page.goto(`youtube/${libraryId}`);
  await expect(page.getByRole('heading', { name: 'YouTube is not set up yet' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Link YouTube account' })).toHaveCount(0);
  await expectNoAxeViolations(page);
});

test('Admin: the integrations page stores the Google client and never shows the secret again', async () => {
  await openAdmin(page, 'Integrations');
  const form = page.getByRole('form', { name: 'YouTube' });
  await expect(form.getByLabel('Authorized redirect URI')).toHaveValue(/\/api\/v1\/youtube\/oauth\/callback$/u);
  await expect(form.getByLabel(/API key/u)).toHaveCount(0);
  await form.getByLabel('OAuth client ID').fill('e2e-client.apps.example');
  await form.getByLabel('OAuth client secret').fill('e2e-client-secret');
  await form.getByRole('button', { name: 'Save YouTube settings' }).click();

  await expect(page.getByText('YouTube settings saved.')).toBeVisible();
  await expect(page.getByText('Linking on')).toBeVisible();
  await expect(form.getByLabel('OAuth client secret')).toHaveValue('');
  await expect(form.getByText('Stored. Leave empty to keep it.')).toHaveCount(1);
  await expectNoAxeViolations(page);
});

test('Account: the settings page links through the consent URL the server built', async () => {
  await page.goto(`youtube/${libraryId}`);
  await page.getByRole('link', { name: 'Link YouTube account' }).click();
  await expect(page).toHaveURL(/\/account\/youtube$/u);
  await expect(page.getByText('No YouTube account linked.')).toBeVisible();
  await expectNoAxeViolations(page);

  await page.getByRole('button', { name: 'Link YouTube account' }).click();
  await expect(page.getByText('Stub consent')).toBeVisible();
  const consent = new URL(page.url());
  expect([consent.origin + consent.pathname, consent.searchParams.get('client_id'), consent.searchParams.get('scope'), consent.searchParams.get('access_type'), consent.searchParams.get('code_challenge_method')]).toEqual([
    'https://accounts.google.com/o/oauth2/v2/auth',
    'e2e-client.apps.example',
    'https://www.googleapis.com/auth/youtube.readonly',
    'offline',
    'S256',
  ]);
  await page.goBack();
});

test('Linked: subscriptions with the bell and new videos, images load under the served CSP, axe clean', async () => {
  await stubLinkedLibrary(page);
  await page.goto(`youtube/${libraryId}`);
  await expect(page.getByRole('heading', { name: libraryName, level: 2 })).toBeVisible();
  const toggle = page.getByRole('button', { name: 'Bell for E2E Werkstatt' });
  await expect(toggle).toHaveAttribute('aria-pressed', 'true');
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-pressed', 'false');
  expect(bells).toEqual([{ on: false }]);

  await expect(page.getByRole('link', { name: 'E2E Werkstatt' }).locator('img')).toHaveJSProperty('naturalWidth', 1);
  const card = page.getByRole('link', { name: 'Regal bauen' });
  await expect(card.locator('img')).toHaveJSProperty('naturalWidth', 1);
  expect(blocked).toEqual([]);
  await expectNoAxeViolations(page);
});

test('Watch: the end of a video counts down to the next of the list and replaces the page with it', async () => {
  await page.getByRole('link', { name: 'Regal bauen' }).click();
  await expect(page).toHaveURL(new RegExp(`/youtube/${libraryId}/watch/${firstVideo}\\?from=feed$`, 'u'));
  await expect(page.frameLocator('iframe').getByText('Stub player')).toBeVisible();
  const overlay = page.getByRole('region', { name: 'Up next: Regal streichen' });
  await expect(overlay).toBeVisible();
  await expect(overlay.getByRole('button', { name: 'Cancel' })).toBeVisible();
  expect(states).toEqual([{ positionSeconds: 99, watched: true }]);

  await overlay.getByRole('button', { name: 'Now' }).click();
  await expect(page).toHaveURL(new RegExp(`/youtube/${libraryId}/watch/${nextVideo}\\?from=feed&autoplay=1$`, 'u'));
  await expect(page.locator('iframe')).toHaveAttribute('src', new RegExp(`^https://www\\.youtube-nocookie\\.com/embed/${nextVideo}\\?.*autoplay=1`, 'u'));
  expect(blocked).toEqual([]);
  await expectNoAxeViolations(page);

  await page.goBack();
  await expect(page.getByRole('heading', { name: libraryName, level: 2 })).toBeVisible();
});

test('Notifications: the line of a new video leads to its watch page, without a video id to the library; the switch carries the server label', async () => {
  const entry = (id: string, title: string | null, text: string, details: Record<string, string>) => ({
    id,
    kind: 'snugshelf.youtube:video',
    createdAt: new Date().toISOString(),
    read: false,
    title,
    text,
    target: { itemId: null, libraryId, kind: null, catalogueId: null },
    details,
  });
  const box = '**/api/v1/notifications?*';
  await page.route(box, (route) =>
    json(route, {
      items: [
        entry('00000000-0000-0000-0000-000000000001', 'Regal bauen', 'New video from E2E Werkstatt: Regal bauen', { videoId: firstVideo, channelTitle: 'E2E Werkstatt' }),
        entry('00000000-0000-0000-0000-000000000002', null, 'New video from a subscribed channel', {}),
      ],
      unread: 2,
      nextBefore: null,
    }),
  );
  await page.goto('account');
  await expect(page.getByRole('switch', { name: 'New YouTube videos' })).toBeChecked();

  await page.getByRole('button', { name: 'Notifications, 2 unread' }).click();
  const panel = page.getByRole('dialog', { name: 'Notifications' });
  await expect(panel.getByRole('link', { name: 'New video from E2E Werkstatt: Regal bauen' })).toHaveAttribute('href', new RegExp(`/youtube/${libraryId}/watch/${firstVideo}$`, 'u'));
  await expect(panel.getByRole('link', { name: 'New video from a subscribed channel' })).toHaveAttribute('href', new RegExp(`/youtube/${libraryId}$`, 'u'));
  await expectNoAxeViolations(page);
  await page.unroute(box);
});

test('Switched off: no card on the integrations page, the account page says so without an error', async () => {
  const off = (route: Route) =>
    route.fulfill({ status: 404, contentType: 'application/problem+json', body: JSON.stringify({ status: 404, code: 'addon.not_found', title: 'Not Found' }) });
  await page.route('**/api/v1/youtube/settings', off);
  await page.route('**/api/v1/youtube/account', off);

  await page.goto('account/youtube?linkError=youtube.oauth_failed');
  await expect(page.getByText('YouTube is disabled on this server. An admin can enable it under Addons.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'YouTube account', level: 2 })).toBeVisible();
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Link YouTube account' })).toHaveCount(0);
  await expectNoAxeViolations(page);

  // The query asks once more after a failure: the card has to stay away until the second answer too.
  let answers = 0;
  page.on('response', (response) => {
    if (response.url().endsWith('/api/v1/youtube/settings')) answers += 1;
  });
  await openAdmin(page, 'Integrations');
  await expect(page.getByRole('heading', { name: 'Integrations', level: 2 })).toBeVisible();
  await expect.poll(() => answers).toBe(2);
  await expect(page.getByRole('form', { name: 'YouTube' })).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'YouTube', exact: true })).toHaveCount(0);
  await expectNoAxeViolations(page);
});
