import { expect, test, type BrowserContext, type Page, type Route } from '@playwright/test';
import { admin, apiSignInAdmin, expectNoAxeViolations, openAdmin, removeLibrary, signIn } from './helpers';

/**
 * YouTube library (plan Feedback I T12, D155 (i)) against the real server: a real `youtube` library, so the CSP it serves
 * allows the youtube-nocookie frame and `i.ytimg.com`. The server never reaches YouTube here: the browser stubs the
 * channel, feed and video answers of this library, the thumbnails and the embedded player, which speaks the postMessage
 * protocol of the IFrame API. Needs only the admin of the initial setup.
 */
test.describe.configure({ mode: 'serial' });

const libraryName = 'E2E YouTube';
const channelId = 'UCe2eeeeeeeeeeeeeeeeeeee';
const videoId = 'E2Evideo001';

// One transparent pixel.
const pixel = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=', 'base64');

// The stubbed player answers the handshake like the real one: progress past 90 % of a 100 s video.
const playerStub = `<!doctype html><html><body><p>Stub player</p><script>
window.addEventListener('message', function (event) {
  var message = JSON.parse(event.data);
  if (message.event !== 'listening') return;
  parent.postMessage(JSON.stringify({ event: 'onReady', id: message.id, channel: 'widget' }), '*');
  parent.postMessage(JSON.stringify({ event: 'infoDelivery', id: message.id, channel: 'widget', info: { currentTime: 95, duration: 100, playerState: 1 } }), '*');
});
</script></body></html>`;

let context: BrowserContext | undefined;
let page: Page;
let libraryId = '';
let followed = false;
let watched = false;
const states: unknown[] = [];
const frameBlocked: string[] = [];

const channel = () => ({ channelId, title: 'E2E Werkstatt', followedAt: '2026-12-10T12:00:00Z', lastFetchedAt: '2026-12-10T12:00:00Z', feedFailing: false });
const video = () => ({
  videoId,
  title: 'Regal bauen',
  channelId,
  channelTitle: 'E2E Werkstatt',
  publishedAt: '2026-12-10T12:00:00Z',
  thumbUrl: `https://i.ytimg.com/vi/${videoId}/hqdefault.jpg`,
  unavailable: false,
  watched,
  positionSeconds: null,
});

const json = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });

async function stubYouTube(target: Page) {
  const base = `**/api/v1/youtube/libraries/${libraryId}`;
  await target.route(`${base}/channels`, async (route) => {
    if (route.request().method() === 'POST') {
      followed = true;
      await json(route, { results: [{ input: channelId, channel: channel(), code: null }] });
      return;
    }
    await json(route, followed ? [channel()] : []);
  });
  await target.route(`${base}/videos?*`, (route) => json(route, { items: followed ? [video()] : [], nextBefore: null }));
  await target.route(`${base}/videos/${videoId}`, (route) => json(route, video()));
  await target.route(`${base}/videos/${videoId}/state`, async (route) => {
    const body = route.request().postDataJSON() as { watched?: boolean };
    states.push(body);
    if (body.watched !== undefined) watched = body.watched;
    await json(route, video());
  });
  await target.route('https://i.ytimg.com/**', (route) => route.fulfill({ status: 200, contentType: 'image/png', body: pixel }));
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
    if (/Content Security Policy/iu.test(message.text())) frameBlocked.push(message.text());
  });
  await stubYouTube(page);
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async ({ browser }) => {
  await context?.close();
  const cleanup = await browser.newContext({ locale: 'en-US' });
  try {
    const authorization = await apiSignInAdmin(cleanup.request);
    if (libraryId !== '') await removeLibrary(cleanup.request, authorization, libraryId);
    const reset = await cleanup.request.put('api/v1/youtube/settings', { headers: { authorization }, data: { clientId: '' } });
    expect(reset.status(), await reset.text()).toBe(200);
  } finally {
    await cleanup.close();
  }
});

test('Follow: the library page follows a channel and lists its videos, axe clean', async () => {
  await page.goto(`youtube/${libraryId}`);
  await expect(page.getByRole('heading', { name: libraryName, level: 2 })).toBeVisible();
  await expect(page.getByText('You do not follow any channel here yet.')).toBeVisible();
  await expect(page.getByText(/Handles \(@name\) need a YouTube API key/u)).toBeVisible();

  await page.getByLabel('Channels to follow').fill(`https://www.youtube.com/channel/${channelId}`);
  await page.getByRole('button', { name: 'Follow', exact: true }).click();

  await expect(page.getByRole('status')).toHaveText('You now follow 1 channel.');
  await expect(page.getByRole('button', { name: 'Unfollow E2E Werkstatt' })).toBeVisible();
  const card = page.getByRole('link', { name: 'Regal bauen' });
  await expect(card).toBeVisible();
  await expect(card.locator('img')).toHaveJSProperty('naturalWidth', 1);
  await expectNoAxeViolations(page);
});

test('Watch: the stubbed player frame loads under the served CSP and its progress marks the video watched', async () => {
  await page.getByRole('link', { name: 'Regal bauen' }).click();
  await expect(page).toHaveURL(new RegExp(`/youtube/${libraryId}/watch/${videoId}$`, 'u'));
  const frame = page.locator('iframe');
  await expect(frame).toHaveAttribute('src', new RegExp(`^https://www\\.youtube-nocookie\\.com/embed/${videoId}\\?enablejsapi=1&origin=`, 'u'));
  await expect(frame).toHaveAttribute('referrerpolicy', 'strict-origin-when-cross-origin');
  await expect(page.frameLocator('iframe').getByText('Stub player')).toBeVisible();

  await expect(page.getByRole('button', { name: 'Watched: Regal bauen – mark as unwatched' })).toBeVisible();
  expect(states).toEqual([{ positionSeconds: 95, watched: true }]);
  expect(frameBlocked).toEqual([]);
  await expectNoAxeViolations(page);

  await page.getByRole('link', { name: `Back to ${libraryName}` }).click();
  await expect(page.locator('iframe')).toHaveCount(0);
  await expect(page.getByRole('heading', { name: libraryName, level: 2 })).toBeVisible();
});

test('Admin: the integrations page stores the Google client and never shows the secret again', async () => {
  await openAdmin(page, 'Integrations');
  const form = page.getByRole('form', { name: 'YouTube' });
  await expect(form.getByLabel('Authorized redirect URI')).toHaveValue(/\/api\/v1\/youtube\/oauth\/callback$/u);
  await form.getByLabel('OAuth client ID').fill('e2e-client.apps.example');
  await form.getByLabel('OAuth client secret').fill('e2e-client-secret');
  await form.getByRole('button', { name: 'Save YouTube settings' }).click();

  await expect(page.getByText('YouTube settings saved.')).toBeVisible();
  await expect(page.getByText('Import on')).toBeVisible();
  await expect(form.getByLabel('OAuth client secret')).toHaveValue('');
  await expect(form.getByText('Stored. Leave empty to keep it.')).toHaveCount(1);
  await expectNoAxeViolations(page);
});
