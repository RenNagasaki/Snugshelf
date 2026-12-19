import { expect, test, type APIRequestContext, type APIResponse } from '@playwright/test';
import { saved, signInForToken } from './helpers';
import { createChannel, livetvAdmin, livetvMediaReady, readLivetvSetup } from './livetv';

/**
 * IPTV export (plan `m6-iptv` owns this file), projects `<run>-livetv` over the library of `<run>-livetv-setup`: an API
 * key created on `/devices`, the M3U and XMLTV URLs of its panel fetched without browser headers, and the stream URL of
 * a client stitching channel tuned in (302 to the live playlist, first segment). Channel numbers 6000-6099.
 */
test.describe.configure({ mode: 'serial' });

const numberOffsets: ReadonlyMap<string, number> = new Map([
  ['prefix-livetv', 0],
  ['lan-livetv', 20],
]);
const titles = ['Direct Probe'];

interface Channel {
  readonly id: string;
  readonly number: number;
}

const escapeRegExp = (value: string) => value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** The stream URL that follows the `#EXTINF` line of `number`, or null when the M3U has no such channel. */
function streamOf(m3u: string, channel: Channel): { readonly extinf: string; readonly url: string } | null {
  const lines = m3u.split('\n');
  const index = lines.findIndex((line) => line.startsWith('#EXTINF:') && line.includes(` tvg-chno="${String(channel.number)}"`));
  if (index < 0) return null;
  const url = lines.slice(index + 1).find((line) => !line.startsWith('#'));
  return url === undefined ? null : { extinf: lines[index] ?? '', url };
}

/** Programmes of one channel in the XMLTV text; -1 when its `channel` element with the number is missing. */
function programmesOf(xml: string, channel: Channel): number {
  const xmltvId = channel.id.replaceAll('-', '');
  const element = new RegExp(`<channel id="${xmltvId}">[\\s\\S]*?</channel>`).exec(xml)?.[0];
  if (element === undefined || !element.includes(`<display-name>${String(channel.number)}</display-name>`)) return -1;
  return (xml.match(new RegExp(`<programme [^>]*channel="${xmltvId}"`, 'g')) ?? []).length;
}

async function fetchText(request: APIRequestContext, url: string): Promise<string> {
  const response = await request.get(url);
  expect(response.status(), `${url}: ${await response.text()}`).toBe(200);
  return response.text();
}

test('IPTV: key from /devices, M3U and XMLTV from its URLs, the stream URL plays', async ({ page, request, baseURL }, testInfo) => {
  test.skip(testInfo.project.name.endsWith('-webkit'), 'IPTV fetches run without a browser; Chromium covers them');
  // At run time, not at file level: the setup project generates the media after the files were collected.
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');
  test.setTimeout(180_000);
  const offset = numberOffsets.get(testInfo.project.name);
  if (offset === undefined) throw new Error(`no channel number offset for project ${testInfo.project.name}`);
  const { libraryId } = readLivetvSetup(testInfo);
  const authorization = await signInForToken(page, livetvAdmin.name, livetvAdmin.password);
  const headers = { authorization };

  const channels: Channel[] = [];
  let keyId: string | null = null;
  try {
    for (const [index, playback] of (['liveHls', 'clientStitching'] as const).entries()) {
      const number = 6000 + offset + index;
      const id = await createChannel(page.request, authorization, { name: `IPTV ${playback} ${testInfo.project.name}`, libraryId, playback, titles, number });
      channels.push({ id, number });
    }
    const stitching = channels[1];

    await page.goto('devices');
    await page.getByLabel('Key name').fill(`IPTV ${testInfo.project.name}`);
    const createdResponse = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/api/v1/users/me/api-keys'));
    await saved(page, () => page.getByRole('button', { name: 'Create API key' }).click());
    keyId = ((await (await createdResponse).json()) as { id: string }).id;
    const panel = page.getByRole('region', { name: 'New API key' });
    const key = await panel.getByLabel('API key', { exact: true }).inputValue();
    expect(key).toMatch(/^snk1_[A-Za-z0-9_-]{43}$/);
    const playlistUrl = await panel.getByLabel('Channel list (M3U)').inputValue();
    const guideUrl = await panel.getByLabel('Guide (XMLTV)').inputValue();
    const iptvRoot = new URL('api/v1/iptv/', baseURL).href;
    const keyQuery = `?api_key=${encodeURIComponent(key)}`;
    expect(playlistUrl).toBe(`${iptvRoot}channels.m3u${keyQuery}`);
    expect(guideUrl).toBe(`${iptvRoot}guide.xml${keyQuery}`);

    const m3u = await fetchText(request, playlistUrl);
    expect(m3u.split('\n')[0]).toBe(`#EXTM3U url-tvg="${guideUrl}" x-tvg-url="${guideUrl}"`);
    for (const channel of channels) {
      const entry = streamOf(m3u, channel);
      expect(entry, `M3U entry of channel ${String(channel.number)}`).not.toBeNull();
      expect(entry?.extinf).toContain(`tvg-id="${channel.id.replaceAll('-', '')}"`);
      expect(entry?.url).toBe(`${iptvRoot}channels/${channel.id}/stream.m3u8${keyQuery}`);
    }

    // `createChannel` returns once `now` answers, which can still be the dead-air fallback before the schedule applies.
    await expect
      .poll(async () => {
        const xml = await fetchText(request, guideUrl);
        return channels.map((c) => programmesOf(xml, c) > 0);
      }, { message: 'XMLTV channel with its number and at least one programme', timeout: 60_000 })
      .toEqual([true, true]);

    const streamUrl = streamOf(m3u, stitching)?.url ?? '';
    // MaxActiveChannels is 2 on the E2E servers and other livetv specs may hold runs: wait out 429 livetv.capacity.
    // The guide above also counts the dead-air rows from before the schedule job: wait out 503 channel.schedule_pending.
    const retryLater = async (response: APIResponse) =>
      response.status() === 429
      || (response.status() === 503 && ((await response.json()) as { code?: string }).code === 'channel.schedule_pending');
    let tuned = await request.get(streamUrl, { maxRedirects: 0 });
    await expect
      .poll(async () => {
        if (await retryLater(tuned)) tuned = await request.get(streamUrl, { maxRedirects: 0 });
        return tuned.status();
      }, { message: 'tune-in answers 302 once a channel run is free and the schedule applies', timeout: 90_000, intervals: [2_000] })
      .toBe(302);
    const location = tuned.headers().location;
    expect(location).toMatch(new RegExp(`^${escapeRegExp(new URL('api/v1/live/', baseURL).href)}${stitching.id}/[^/]+/[^/]+/live\\.m3u8$`));

    let playlist = '';
    await expect
      .poll(async () => {
        const response = await request.get(location);
        playlist = response.ok() ? await response.text() : '';
        return playlist.includes('#EXT-X-PROGRAM-DATE-TIME:') && playlist.split('\n').some((l) => l.endsWith('.m4s'));
      }, { message: 'live playlist with a program date-time and a segment', timeout: 60_000 })
      .toBe(true);
    const lines = playlist.split('\n');
    const init = /#EXT-X-MAP:URI="([^"]+)"/.exec(playlist)?.[1];
    expect(init, playlist).toBeDefined();
    const segment = lines.find((l) => l.endsWith('.m4s')) ?? '';
    for (const [uri, box] of [[init ?? '', 'ftyp'], [segment, 'moof']] as const) {
      const response = await request.get(new URL(uri, location).href);
      expect(response.status(), uri).toBe(200);
      expect(response.headers()['content-type']).toBe('video/mp4');
      expect((await response.body()).subarray(0, 4096).includes(box), `${uri} starts with a ${box} box`).toBe(true);
    }
  } finally {
    if (keyId !== null) {
      const deleted = await page.request.delete(`api/v1/users/me/api-keys/${keyId}`, { headers });
      expect.soft(deleted.status(), await deleted.text()).toBe(204);
    }
    for (const channel of channels) {
      const deleted = await page.request.delete(`api/v1/channels/${channel.id}`, { headers });
      expect.soft(deleted.status(), await deleted.text()).toBe(204);
    }
  }
});
