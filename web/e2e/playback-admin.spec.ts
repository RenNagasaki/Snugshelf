import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, openAdmin, signInForToken } from './helpers';

/**
 * M3 Welle 2 (Plan `m3-player-web`): Limits je User auf „Users“ (M-4: leer = unbegrenzt, Mbit/s) und Admin „Aktivität“
 * (leer, mit einer Session, Stoppen). Braucht den User `bob` aus admin.spec.ts, läuft in `<lauf>-playback`. Die Zeile
 * mit einer Session ist gemockt (`GET /activity`), echte Sessions brauchen echte Medien (Nachzug M3).
 */
test.describe.configure({ mode: 'serial' });

const bob = 'bob';
let context: BrowserContext;
let page: Page;
let authorization = '';

test.beforeAll(async ({ browser }) => {
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context.close();
});

test('Limits je User: setzen, neu laden, leeren → leer', async () => {
  await openAdmin(page, 'Users');
  const form = page.getByRole('form', { name: `Playback limits for ${bob}` });
  await expect(form).toBeVisible();
  await form.getByLabel(`Max. streams for ${bob}`).fill('2');
  await form.getByLabel(`Max. transcodes for ${bob}`).fill('1');
  await form.getByLabel(`Max. remote bitrate in Mbit/s for ${bob}`).fill('8');
  await form.getByRole('button', { name: `Save limits for ${bob}` }).click();
  await expect(form.getByLabel(`Max. remote bitrate in Mbit/s for ${bob}`)).toHaveValue('8');

  const users = await page.request.get('api/v1/users', { headers: { authorization } });
  const stored = ((await users.json()) as { name: string; maxStreams: number; maxTranscodes: number; maxRemoteBitrate: number }[]).find((u) => u.name === bob);
  expect([stored?.maxStreams, stored?.maxTranscodes, stored?.maxRemoteBitrate]).toEqual([2, 1, 8_000_000]);

  await page.reload();
  const reloaded = page.getByRole('form', { name: `Playback limits for ${bob}` });
  await expect(reloaded.getByLabel(`Max. streams for ${bob}`)).toHaveValue('2');
  await expect(reloaded.getByLabel(`Max. transcodes for ${bob}`)).toHaveValue('1');
  await expectNoAxeViolations(page);

  // Negativ: eigener Text, nichts gesendet.
  await reloaded.getByLabel(`Max. streams for ${bob}`).fill('-1');
  await reloaded.getByRole('button', { name: `Save limits for ${bob}` }).click();
  await expect(reloaded.getByRole('alert')).toHaveText('Limits must be empty (unlimited) or 0 and higher.');

  for (const label of ['Max. streams', 'Max. transcodes', 'Max. remote bitrate in Mbit/s']) await reloaded.getByLabel(`${label} for ${bob}`).fill('');
  await reloaded.getByRole('button', { name: `Save limits for ${bob}` }).click();
  await expect(reloaded.getByRole('alert')).toHaveCount(0);
  await expect
    .poll(async () => {
      const list = (await (await page.request.get('api/v1/users', { headers: { authorization } })).json()) as { name: string; maxStreams: number | null }[];
      return list.find((u) => u.name === bob)?.maxStreams ?? 0;
    })
    .toBe(0);
  await page.reload();
  const cleared = page.getByRole('form', { name: `Playback limits for ${bob}` });
  for (const label of ['Max. streams', 'Max. transcodes', 'Max. remote bitrate in Mbit/s']) await expect(cleared.getByLabel(`${label} for ${bob}`)).toHaveValue('');
});

test('Aktivität: leer, mit einer Session, Stoppen per DELETE', async () => {
  test.setTimeout(240_000);
  // Andere Specs dieses Laufs spielen nur mit gemocktem decide, browse.spec.ts beendet seine Session beim Verlassen. Eine
  // Session ohne Stopp verschwindet nach `Playback:ActiveStreamSeconds` (120 s) aus der Liste.
  await expect
    .poll(async () => ((await (await page.request.get('api/v1/activity', { headers: { authorization } })).json()) as unknown[]).length, { timeout: 180_000, intervals: [2_000] })
    .toBe(0);
  await openAdmin(page, 'Dashboard');
  await expect(page.getByRole('heading', { name: 'Dashboard', level: 2 })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Now playing' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'CPU' })).toBeVisible();
  await expect(page.getByText('Nothing is playing right now.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Transcoding' })).toBeVisible();
  await expectNoAxeViolations(page);

  const session = '00000000-0000-4000-8000-00000000e2e2';
  let stopped = false;
  await page.route('**/api/v1/activity', (route) =>
    route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify(
        stopped
          ? []
          : [
              {
                sessionId: session,
                userId: '00000000-0000-4000-8000-0000000000b0',
                deviceId: '00000000-0000-4000-8000-0000000000d0',
                itemId: '00000000-0000-4000-8000-0000000000e0',
                mode: 'transcode',
                reasons: ['video_codec_unsupported'],
                state: 'active',
                isRemote: false,
                positionTicks: 6_000_000_000,
                paused: true,
                startedAt: '2026-11-23T10:00:00Z',
                lastStreamedAt: '2026-11-23T10:10:00Z',
                userName: bob,
                deviceName: 'Firefox on Linux',
                itemTitle: 'Pilot',
                encoder: 'libx264',
                showTitle: 'Player Show',
                seasonNumber: 1,
                episodeNumber: 1,
              },
            ],
      ),
    }),
  );
  await page.route(`**/api/v1/sessions/${session}`, async (route) => {
    stopped = route.request().method() === 'DELETE';
    await route.fulfill({ contentType: 'application/json', body: JSON.stringify({ id: session, itemId: 'x', mode: 'transcode', state: 'ended', endReason: 'stopped' }) });
  });
  await page.reload();
  const row = page.getByRole('row', { name: /Player Show · S01E01 · Pilot/ });
  await expect(row).toBeVisible();
  await expect(row).toContainText('Transcode (Video codec not supported)');
  await expect(row).toContainText('10:00 (paused)');
  await expect(row).toContainText('libx264');
  await expectNoAxeViolations(page);
  await row.getByRole('button', { name: `Stop Player Show · S01E01 · Pilot for ${bob}` }).click();
  await expect(page.getByText('Nothing is playing right now.')).toBeVisible();
  expect(stopped).toBe(true);
  await page.unrouteAll({ behavior: 'ignoreErrors' });
});
