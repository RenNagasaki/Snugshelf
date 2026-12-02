import { expect, test } from '@playwright/test';
import { signInForToken } from './helpers';
import { createChannel, livetvAdmin, livetvMediaReady, readLivetvSetup } from './livetv';

/**
 * Client stitching (plan `m6-stitch` owns this file). Projects `<run>-livetv` and `<run>-livetv-webkit` over the library
 * of `<run>-livetv-setup`. Wave 0d smoke: the page of a channel with playback `clientStitching` mounts no engine yet.
 */
test.describe.configure({ mode: 'serial' });

test('client stitching: the channel page says it cannot play yet (wave 0d)', async ({ page }, testInfo) => {
  // At run time, not at file level: the setup project generates the media after the files were collected.
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');
  const { libraryId } = readLivetvSetup(testInfo);
  const authorization = await signInForToken(page, livetvAdmin.name, livetvAdmin.password);
  const id = await createChannel(page.request, authorization, { name: `Stitch ${testInfo.project.name}`, libraryId, playback: 'clientStitching' });
  await page.goto(`livetv/${id}`);
  const player = page.locator('.livetv-player');
  await expect(player).toHaveAttribute('data-page-state', 'unavailable');
  await expect(player.getByRole('status')).toHaveText('This channel cannot be played here yet.');
});
