import { spawnSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { join } from 'node:path';
import { expect, test } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createAdmin } from './helpers';
import { e2eFfmpeg, livetvAdmin, livetvMediaFolder, livetvMediaInCi, livetvMediaReady, writeLivetvSetup } from './livetv';

/**
 * Project `<run>-livetv-setup` (M6 wave 0d), after `<run>-cleanup` at the end of the chain: real media into a sibling
 * folder of `E2E_MEDIA_PATH` (locally here, in CI by the pipeline), one library over it, the admin `livetv-admin`, and
 * the library id for the specs (`readLivetvSetup`). Skips without ffmpeg like `playback-media.spec.ts`.
 */
test('Live TV: library over real media and the livetv admin', async ({ playwright, baseURL }, testInfo) => {
  // make-media.sh, a scan with ffprobe and two calls under the limit `auth`.
  test.setTimeout(330_000);
  const folder = livetvMediaFolder();
  if (!livetvMediaInCi && !existsSync(join(folder, 'Direct Probe (2021)'))) {
    const made = spawnSync('sh', [join(import.meta.dirname, 'make-media.sh'), e2eFfmpeg(), folder], { encoding: 'utf8' });
    if (made.status !== 0) console.warn(`E2E: no Live TV media (${made.error?.message ?? made.stderr.trim()})`);
  }
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');

  const api = await playwright.request.newContext({ baseURL });
  try {
    const authorization = await apiSignInAdmin(api);
    await createAdmin(api, authorization, livetvAdmin.name, livetvAdmin.password);
    const libraryId = await addScannedLibrary(api, authorization, 'Live TV Media', 'movies', folder);
    const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
    expect(((await list.json()) as { items: { title: string }[] }).items.map((i) => i.title)).toContain('Direct Probe');
    writeLivetvSetup(testInfo, { libraryId });
  } finally {
    await api.dispose();
  }
});
