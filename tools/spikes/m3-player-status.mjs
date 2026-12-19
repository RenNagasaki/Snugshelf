// Spike M3 „Sieht der Player den HTTP-Status?“ (ROADMAP M3, Ergebnis in docs/features/PLAYBACK.md › „Spikes M3“).
// Ein Server liefert HLS-fMP4 und eine progressive MP4 und antwortet je Szenario bei einem Segment, dem Init-Segment,
// dem Manifest oder mitten in der Range-Wiedergabe mit 401/403/404/429/500/503. Der Browser protokolliert
// Hls.Events.ERROR, <video>-Fehler und der Server die Requests je Datei (zeigt Retries).
//
//   Medien (einmal, in einen eigenen Ordner):
//     ffmpeg -f lavfi -i testsrc2=size=1280x720:rate=25 -f lavfi -i sine=f=440:sample_rate=48000 -t 30 \
//       -c:v libx264 -preset veryfast -g 50 -c:a aac -pix_fmt yuv420p -movflags +faststart media/prog.mp4
//     ffmpeg -i media/prog.mp4 -c copy -f hls -hls_time 4 -hls_playlist_type vod -hls_segment_type fmp4 \
//       -hls_segment_filename media/seg%03d.m4s media/index.m3u8
//   Lauf: SPIKE_DIR=<Ordner mit media/> PW_PATH=web/node_modules/playwright HLSJS=<…/hls.js/dist/hls.min.js> \
//         node tools/spikes/m3-player-status.mjs [chromium|firefox|webkit]
//   chromium läuft als Google Chrome (H.264), firefox/webkit nach `npx playwright install firefox webkit`.
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
const require = createRequire(import.meta.url);
const { chromium, firefox, webkit } = require(path.resolve(process.env.PW_PATH));

const dir = path.resolve(process.env.SPIKE_DIR);
const media = path.join(dir, 'media');
const hlsJs = fs.readFileSync(process.env.HLSJS);
const counts = new Map();
let fails = new Map(); // scenario → remaining failure budget (Infinity = immer)

function serveFile(req, res, file) {
  const stat = fs.statSync(file);
  const type = file.endsWith('.m3u8') ? 'application/vnd.apple.mpegurl' : file.endsWith('.mp4') ? 'video/mp4' : 'video/iso.segment';
  const m = /bytes=(\d+)-(\d*)/.exec(req.headers.range ?? '');
  if (m) {
    const start = +m[1];
    // Kleine Antworten erzwingen weitere Range-Requests (wie ein Player, der nachlädt).
    const end = Math.min(m[2] ? +m[2] : stat.size - 1, start + 256 * 1024 - 1, stat.size - 1);
    res.writeHead(206, { 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Range': `bytes ${start}-${end}/${stat.size}`, 'Content-Length': end - start + 1 });
    fs.createReadStream(file, { start, end }).pipe(res);
  } else {
    res.writeHead(200, { 'Content-Type': type, 'Accept-Ranges': 'bytes', 'Content-Length': stat.size, 'Cache-Control': 'no-store' });
    fs.createReadStream(file).pipe(res);
  }
}

const server = http.createServer((req, res) => {
  const url = new URL(req.url, 'http://x');
  if (url.pathname === '/hls.js') { res.writeHead(200, { 'Content-Type': 'text/javascript' }); return res.end(hlsJs); }
  if (url.pathname === '/page') { res.writeHead(200, { 'Content-Type': 'text/html' }); return res.end('<!doctype html><video muted playsinline></video><script src="/hls.js"></script>'); }
  const m = /^\/s\/([^/]+)\/(.+)$/.exec(url.pathname);
  if (!m) { res.writeHead(404); return res.end(); }
  const [, scen, name] = m;
  const key = `${scen}/${name}`;
  counts.set(key, (counts.get(key) ?? 0) + 1);
  const [what, status] = scen.split('-'); // z. B. seg2-429, init-401, manifest-401, progmid-401
  const hit = (what === 'seg2' && name === 'seg002.m4s') || (what === 'init' && name === 'init.mp4')
    || (what === 'manifest' && name === 'index.m3u8')
    || (what === 'progmid' && name === 'prog.mp4' && (counts.get(key) ?? 0) > 2)
    || (what === 'progstart' && name === 'prog.mp4');
  if (hit && status) {
    const budget = fails.get(scen) ?? Infinity;
    if (budget > 0) {
      fails.set(scen, budget - 1);
      res.writeHead(+status, { 'Content-Type': 'application/problem+json', 'Retry-After': '1' });
      return res.end(JSON.stringify({ code: 'playback.test' }));
    }
  }
  serveFile(req, res, path.join(media, name));
});
await new Promise((r) => server.listen(0, '127.0.0.1', r));
const base = `http://127.0.0.1:${server.address().port}`;

async function inPage(page, mode, src, waitMs) {
  return page.evaluate(async ({ mode, src, waitMs }) => {
    const v = document.querySelector('video');
    const log = [];
    const t0 = performance.now();
    const ts = () => Math.round(performance.now() - t0);
    v.addEventListener('error', () => log.push({ t: ts(), ev: 'video.error', code: v.error?.code, message: v.error?.message }));
    v.addEventListener('stalled', () => log.push({ t: ts(), ev: 'stalled' }));
    let hls;
    if (mode === 'hls') {
      if (!window.Hls.isSupported()) return [{ ev: 'hls.js nicht unterstützt' }];
      hls = new window.Hls({ debug: false });
      hls.on(window.Hls.Events.ERROR, (_e, d) => log.push({ t: ts(), ev: 'hls.ERROR', type: d.type, details: d.details, fatal: d.fatal,
        code: d.response?.code, text: d.response?.text, errorAction: d.errorAction?.action, retryCount: d.errorAction?.retryCount, frag: d.frag?.sn }));
      hls.loadSource(src); hls.attachMedia(v);
    } else {
      v.src = src;
    }
    v.play().catch((e) => log.push({ t: ts(), ev: 'play() rejected', name: e.name }));
    await new Promise((r) => setTimeout(r, waitMs));
    log.push({ t: ts(), ev: 'end', currentTime: Math.round(v.currentTime), readyState: v.readyState, networkState: v.networkState });
    hls?.destroy();
    return log;
  }, { mode, src, waitMs });
}

const scenarios = [
  ['hls', 'ok'], ['hls', 'seg2-401'], ['hls', 'seg2-403'], ['hls', 'seg2-404'], ['hls', 'seg2-429'], ['hls', 'seg2-500'], ['hls', 'seg2-503'],
  ['hls', 'init-401'], ['hls', 'manifest-401'], ['hls', 'manifest-429'], ['hls', 'seg2-429:1'],
  ['native-hls', 'seg2-401'], ['native-hls', 'seg2-429'],
  ['prog', 'ok'], ['prog', 'progstart-401'], ['prog', 'progmid-401'], ['prog', 'progmid-429'],
];
const only = process.argv[2];
const browsers = { chromium: () => chromium.launch({ channel: 'chrome' }), firefox: () => firefox.launch(), webkit: () => webkit.launch() };
const out = {};
for (const [bname, launch] of Object.entries(browsers)) {
  if (only && only !== bname) continue;
  const browser = await launch();
  for (const [mode, scenSpec] of scenarios) {
    const [scen, budget] = scenSpec.split(':');
    fails = new Map(budget ? [[scen, +budget]] : []);
    for (const k of [...counts.keys()]) if (k.startsWith(scen + '/')) counts.delete(k);
    const page = await browser.newPage();
    await page.goto(`${base}/page`);
    const file = mode === 'prog' ? 'prog.mp4' : 'index.m3u8';
    let log;
    if (mode === 'native-hls') {
      const can = await page.evaluate(() => document.querySelector('video').canPlayType('application/vnd.apple.mpegurl'));
      if (!can) { await page.close(); continue; }
      log = await inPage(page, 'prog', `${base}/s/${scen}/${file}`, 12000);
    } else log = await inPage(page, mode, `${base}/s/${scen}/${file}`, 12000);
    await page.close();
    const reqs = Object.fromEntries([...counts].filter(([k]) => k.startsWith(scen + '/')).map(([k, v]) => [k.slice(scen.length + 1), v]));
    out[`${bname} ${mode} ${scenSpec}`] = { log, reqs };
    console.log(`\n### ${bname} ${mode} ${scenSpec}  Requests: ${JSON.stringify(reqs)}`);
    for (const l of log) console.log('  ' + JSON.stringify(l));
  }
  await browser.close();
}
fs.writeFileSync(path.join(dir, 'result.json'), JSON.stringify(out, null, 1));
server.close();
