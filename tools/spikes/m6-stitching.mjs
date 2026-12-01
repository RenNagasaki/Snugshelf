// Spike M6 S2 "client stitching" (plan 2026-12-01-m6-spikes, task T4, result in tools/spikes/m6-stitching.md).
// Starts a real Snugshelf server (SQLite, temp data folder, free port) the way web/e2e/serve.mjs does, creates an
// admin and a movie library with generated media, and drives a minimal test page (not the WebUI) in Playwright
// Chromium and WebKit. The page uses the real API (decide, sessions) and plays direct play through <video src> and
// remux through hls.js. It measures the gap between the end of one item and the first `playing` of the next, with
// and without preloading, a chain of three 5 s fillers, out-point/in-point handling (mid-roll) and tune-in position.
//
// Setup (once per checkout; cap = floor(0.8 x cores), e.g. `sysctl -n hw.ncpu` on macOS, `nproc` on Linux):
//   dotnet build Snugshelf.slnx -m:<cap>                                       (~15 s incremental, ~2 min clean)
//   cd web && npm ci && npx playwright install chromium webkit                (~1 min)
//   cd web && GOMAXPROCS=<cap> UV_THREADPOOL_SIZE=<cap> npm run build          (~20 s)
//   (each setup line starts from the repo root)
// Run (from the repo root; needs ffmpeg: FFMPEG=<path>, else jellyfin-ffmpeg, else PATH). Runtimes measured with the
// defaults (5 runs, session 3 runs) on an 18-core laptop; they are dominated by real-time playback, not by CPU:
//   node tools/spikes/m6-stitching.mjs                    all experiments, both browsers   (~75 min)
//   node tools/spikes/m6-stitching.mjs tunein             tune-in at 0/17/61 s             (~2 min per browser)
//   node tools/spikes/m6-stitching.mjs gaps               four transitions, +-preload      (~10 min per browser)
//   node tools/spikes/m6-stitching.mjs filler             three 5 s fillers, +-preload     (~5 min per browser)
//   node tools/spikes/m6-stitching.mjs midroll            out-point/in-point, two stops    (~4 min per browser)
//   node tools/spikes/m6-stitching.mjs session            preload vs one session/device    (~17 min per browser)
// Options: --browsers=chromium,webkit  --runs=5 (runs per case; session uses ceil(runs/2))  --json=<file> (raw data).
// Only one browser plays at a time and FFmpeg only remuxes (stream copy), far below the cap; media generation uses
// `-threads <cap>`. A chain that hangs is abandoned after 240 s and listed under "Failed runs".
// Media setup (generation, server start, scan) adds ~15 s. The server and the temp folder are removed at the end.
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync, openSync } from 'node:fs';
import { createRequire } from 'node:module';
import net from 'node:net';
import os from 'node:os';
import { join, resolve } from 'node:path';

const repo = resolve(import.meta.dirname, '../..');
const require = createRequire(import.meta.url);
const { chromium, webkit } = require(join(repo, 'web/node_modules/playwright'));
const hlsJs = readFileSync(join(repo, 'web/node_modules/hls.js/dist/hls.min.js'));
const hlsVersion = JSON.parse(readFileSync(join(repo, 'web/node_modules/hls.js/package.json'), 'utf8')).version;
const playwrightVersion = JSON.parse(readFileSync(join(repo, 'web/node_modules/playwright/package.json'), 'utf8')).version;

const args = process.argv.slice(2);
const option = (name, fallback) => args.find((a) => a.startsWith(`--${name}=`))?.slice(name.length + 3) ?? fallback;
const allExperiments = ['tunein', 'gaps', 'filler', 'midroll', 'session'];
const chosen = args.filter((a) => !a.startsWith('--'));
const experiments = chosen.length === 0 ? allExperiments : chosen;
for (const e of experiments) if (!allExperiments.includes(e)) throw new Error(`unknown experiment ${e} (${allExperiments.join(', ')})`);
const browsers = option('browsers', 'chromium,webkit').split(',');
const runs = Number(option('runs', '5'));
const jsonOut = option('json', '');

function machineCap() {
  const cores = os.cpus().length;
  return { cores, cap: Math.max(1, Math.floor(0.8 * cores)), memGb: Math.round(os.totalmem() / 2 ** 30) };
}
const { cores, cap, memGb } = machineCap();

function findFfmpeg() {
  if (process.env.FFMPEG) return process.env.FFMPEG;
  if (existsSync('/usr/lib/jellyfin-ffmpeg/ffmpeg')) return '/usr/lib/jellyfin-ffmpeg/ffmpeg';
  return 'ffmpeg';
}
const ffmpeg = findFfmpeg();

const serverDir = join(repo, 'src/Snugshelf.Server');
const dll = join(serverDir, 'bin/Debug/net10.0/Snugshelf.Server.dll');
if (!existsSync(dll)) throw new Error(`${dll} missing: run 'dotnet build Snugshelf.slnx -m:${cap}' first`);
if (!existsSync(join(serverDir, 'wwwroot/index.html'))) throw new Error('wwwroot missing: run "npm run build" in web/ first');

const itemSeconds = 90;
const fillerSeconds = 5;
const fps = 25;
const media = {
  dpA: { folder: 'Spike Direct A (2001)', ext: 'mp4', seconds: itemSeconds },
  dpB: { folder: 'Spike Direct B (2002)', ext: 'mp4', seconds: itemSeconds },
  rxC: { folder: 'Spike Remux C (2003)', ext: 'mkv', seconds: itemSeconds },
  rxD: { folder: 'Spike Remux D (2004)', ext: 'mkv', seconds: itemSeconds },
  f1: { folder: 'Spike Filler One (2005)', ext: 'mp4', seconds: fillerSeconds },
  f2: { folder: 'Spike Filler Two (2006)', ext: 'mp4', seconds: fillerSeconds },
  f3: { folder: 'Spike Filler Three (2007)', ext: 'mp4', seconds: fillerSeconds },
};

function makeMedia(dir) {
  for (const m of Object.values(media)) {
    const target = join(dir, m.folder);
    mkdirSync(target, { recursive: true });
    const file = join(target, `${m.folder}.${m.ext}`);
    // Keyframe every 2 s (-g 50 at 25 fps): out-points like 13.3 s are never on a keyframe.
    const r = spawnSync(ffmpeg, ['-hide_banner', '-nostdin', '-loglevel', 'error', '-y', '-threads', String(cap),
      '-f', 'lavfi', '-i', `testsrc2=size=1280x720:rate=${fps}:duration=${m.seconds}`,
      '-f', 'lavfi', '-t', String(m.seconds), '-i', 'anullsrc=channel_layout=stereo:sample_rate=48000',
      '-map', '0:v', '-map', '1:a', '-c:v', 'libx264', '-preset', 'veryfast', '-profile:v', 'high', '-pix_fmt', 'yuv420p',
      '-g', '50', '-keyint_min', '50', '-sc_threshold', '0', '-c:a', 'aac', '-ac', '2', '-b:a', '96k',
      ...(m.ext === 'mp4' ? ['-movflags', '+faststart'] : []), file], { encoding: 'utf8' });
    if (r.status !== 0) throw new Error(`ffmpeg failed for ${m.folder}: ${r.stderr ?? r.error?.message}`);
  }
}

function freePort() {
  return new Promise((ok, fail) => {
    const s = net.createServer();
    s.once('error', fail);
    s.listen(0, '127.0.0.1', () => {
      const { port } = s.address();
      s.close(() => ok(port));
    });
  });
}

const setupToken = 'm6-stitching-setup-token-0123456789';
const adminUser = { username: 'spike-admin', password: 'spike admin password 1' };

function startServer(root, port) {
  for (const d of ['config', 'cache', 'transcode']) mkdirSync(join(root, d), { recursive: true });
  const log = openSync(join(root, 'server.log'), 'a');
  return spawn('dotnet', [dll], {
    cwd: serverDir,
    stdio: ['ignore', log, log],
    env: {
      ...process.env,
      ASPNETCORE_ENVIRONMENT: 'Production',
      SNUGSHELF__Http__Port: String(port),
      SNUGSHELF__Http__BaseUrl: '',
      SNUGSHELF__Paths__Config: join(root, 'config'),
      SNUGSHELF__Paths__Cache: join(root, 'cache'),
      SNUGSHELF__Paths__Transcode: join(root, 'transcode'),
      SNUGSHELF__Database__Provider: 'sqlite',
      SNUGSHELF__Database__SqlitePath: join(root, 'config/data/snugshelf.db'),
      SNUGSHELF__Setup__Token: setupToken,
      SNUGSHELF__Http__RateLimits__Auth__PermitLimit: '1000',
      SNUGSHELF__Http__RateLimits__Api__PermitLimit: '100000',
    },
  });
}

let base = '';
async function call(method, path, body, token) {
  const headers = { 'content-type': 'application/json' };
  if (token) headers.authorization = `Bearer ${token}`;
  const r = await fetch(new URL(path, base), { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
  const text = await r.text();
  if (!r.ok) throw new Error(`${method} ${path} -> ${r.status} ${text}`);
  return text ? JSON.parse(text) : null;
}

async function waitReady(child) {
  const deadline = Date.now() + 90_000;
  while (Date.now() < deadline) {
    if (child.exitCode !== null) throw new Error(`server exited with ${child.exitCode} (see server.log)`);
    try {
      const r = await fetch(new URL('api/v1/system/info', base));
      if (r.ok) return;
    } catch { /* not listening yet */ }
    await new Promise((r) => setTimeout(r, 250));
  }
  throw new Error('server not ready after 90 s');
}

class Device {
  constructor(name) { this.name = name; this.refresh = ''; this.deviceId = null; }
  async login() {
    const t = await call('POST', 'api/v1/auth/login', { ...adminUser, deviceId: null, deviceName: this.name, platform: 'spike', appVersion: '0' });
    this.refresh = t.refreshToken;
    this.deviceId = t.deviceId;
    return t.accessToken;
  }
  // Access tokens expire after minutes; every run gets a fresh one for the same device.
  async token() {
    const t = await call('POST', 'api/v1/auth/refresh', { refreshToken: this.refresh });
    this.refresh = t.refreshToken;
    return t.accessToken;
  }
}

async function prepareLibrary(folder, token) {
  const lib = await call('POST', 'api/v1/libraries', { name: 'Spike', type: 'movies', folders: [folder] }, token);
  const scan = await call('POST', `api/v1/libraries/${lib.id}/scan`, null, token);
  const deadline = Date.now() + 120_000;
  for (;;) {
    const job = await call('GET', `api/v1/jobs/${scan.jobId}`, undefined, token);
    if (job.state === 'succeeded') break;
    if (job.state === 'failed' || Date.now() > deadline) throw new Error(`scan job ${job.state}`);
    await new Promise((r) => setTimeout(r, 300));
  }
  const list = await call('GET', `api/v1/items?libraryId=${lib.id}&kind=movie&pageSize=100`, undefined, token);
  const ids = {};
  for (const [key, m] of Object.entries(media)) {
    const title = m.folder.replace(/ \(\d{4}\)$/, '');
    const hit = list.items.find((i) => i.title === title);
    if (!hit) throw new Error(`${title} not in the library`);
    ids[key] = hit.id;
  }
  return ids;
}

// Runs inside the test page. Plays a chain of steps through the real API, one <video> per loaded item.
function pageMain() {
  const PROFILE = {
    containers: ['mp4', 'hls-fmp4'],
    video: [{ codec: 'h264', maxLevel: '5.1', profiles: ['Constrained Baseline', 'Baseline', 'Main', 'High', 'Progressive High', 'Constrained High'], maxBitDepth: 8 }],
    audio: [{ codec: 'aac', maxChannels: 6 }],
    subtitles: { text: ['webvtt'], image: false },
  };
  const now = () => performance.now();
  const delay = (ms) => new Promise((r) => setTimeout(r, ms));

  async function api(token, method, path, body) {
    const r = await fetch(path, { method, headers: { authorization: `Bearer ${token}`, 'content-type': 'application/json' }, body: body === undefined ? undefined : JSON.stringify(body) });
    const text = await r.text();
    return { status: r.status, body: text ? JSON.parse(text) : null };
  }
  async function decide(token, itemId, seconds) {
    const r = await api(token, 'POST', '/api/v1/playback/decide', { itemId, deviceProfile: PROFILE, uiLanguage: 'en', subtitleOff: true, positionTicks: Math.round(seconds * 1e7) });
    if (r.status !== 200) throw new Error(`decide -> ${r.status} ${JSON.stringify(r.body)}`);
    return r.body;
  }
  // Same 4xx rule as web/src/player/hls.ts (retryUnless4xx), otherwise hls.js defaults like the WebUI.
  function hlsConfig(start) {
    const D = window.Hls.DefaultConfig;
    const rule = (p) => ({ default: { ...p.default, errorRetry: p.default.errorRetry === null ? null : { ...p.default.errorRetry, shouldRetry: (_c, _n, _t, resp, retry) => (resp?.code >= 400 && resp?.code < 500 ? false : retry) } } });
    return { startPosition: start, fragLoadPolicy: rule(D.fragLoadPolicy), playlistLoadPolicy: rule(D.playlistLoadPolicy), manifestLoadPolicy: rule(D.manifestLoadPolicy) };
  }

  let z = 10;
  class Slot {
    constructor() {
      const v = document.createElement('video');
      v.muted = true;
      v.setAttribute('muted', '');
      v.playsInline = true;
      v.preload = 'auto';
      v.style.zIndex = '0';
      document.body.append(v);
      this.v = v;
      this.hls = null;
      this.errors = [];
      this.waiting = { count: 0, ms: 0, since: null };
      this.lastFrame = null;
      this.frameWaiters = [];
      this.endHandlers = [];
      v.addEventListener('waiting', () => { if (this.playedOnce) { this.waiting.count++; this.waiting.since = now(); } });
      v.addEventListener('playing', () => {
        this.playedOnce = true;
        if (this.waiting.since !== null) { this.waiting.ms += now() - this.waiting.since; this.waiting.since = null; }
      });
      v.addEventListener('error', () => { this.errors.push(`video.error ${v.error?.code} ${v.error?.message ?? ''}`.trim()); this.fail('video.error'); });
      if (v.requestVideoFrameCallback) {
        const cb = (_t, m) => {
          this.lastFrame = { mediaTime: m.mediaTime, at: m.expectedDisplayTime };
          for (const w of [...this.frameWaiters]) w(m);
          if (this.v) v.requestVideoFrameCallback(cb);
        };
        v.requestVideoFrameCallback(cb);
      }
    }
    fail(reason) { for (const h of this.endHandlers) h(reason); }
    async load(decision, start) {
      this.decision = decision;
      this.mode = decision.mode;
      const url = new URL(decision.streamUrl, location.origin + '/').href;
      if (decision.mode === 'directPlay') {
        const meta = new Promise((r, f) => { this.v.addEventListener('loadedmetadata', r, { once: true }); setTimeout(() => f(new Error('loadedmetadata timeout')), 30000); });
        this.v.src = url;
        await meta;
        if (start > 0) {
          const seeked = new Promise((r, f) => { this.v.addEventListener('seeked', r, { once: true }); setTimeout(() => f(new Error('seeked timeout')), 30000); });
          this.v.currentTime = start;
          await seeked;
        }
      } else {
        const hls = new window.Hls(hlsConfig(start));
        this.hls = hls;
        hls.on(window.Hls.Events.ERROR, (_e, d) => {
          this.errors.push(`hls ${d.details}${d.response?.code ? ' ' + d.response.code : ''}${d.fatal ? ' fatal' : ''}`);
          if (d.fatal) this.fail(`hls.${d.details}`);
        });
        hls.loadSource(url);
        hls.attachMedia(this.v);
      }
    }
    ready(timeoutMs = 30000) {
      if (this.v.readyState >= 3) return Promise.resolve(true);
      return new Promise((r) => {
        const t = setTimeout(() => r(false), timeoutMs);
        this.v.addEventListener('canplay', () => { clearTimeout(t); r(true); }, { once: true });
      });
    }
    // First frame presented at or after `after` (rVFC expectedDisplayTime).
    firstFrameAfter(after, timeoutMs = 30000) {
      return new Promise((r) => {
        const t = setTimeout(() => { this.frameWaiters = this.frameWaiters.filter((x) => x !== w); r(null); }, timeoutMs);
        const w = (m) => {
          if (m.expectedDisplayTime < after) return;
          clearTimeout(t);
          this.frameWaiters = this.frameWaiters.filter((x) => x !== w);
          r({ mediaTime: m.mediaTime, at: m.expectedDisplayTime });
        };
        this.frameWaiters.push(w);
      });
    }
    // First change of currentTime after `after`, polled per animation frame (works where rVFC stays silent).
    firstAdvance(timeoutMs = 30000) {
      const p0 = this.v.currentTime;
      const t0 = now();
      return new Promise((r) => {
        const tick = () => {
          if (!this.v) return r(null);
          if (this.v.currentTime !== p0 && !this.v.paused) return r({ pos: this.v.currentTime, at: now() });
          if (now() - t0 > timeoutMs) return r(null);
          requestAnimationFrame(tick);
        };
        requestAnimationFrame(tick);
      });
    }
    bufferedAhead() {
      const b = this.v.buffered;
      for (let i = 0; i < b.length; i++) if (b.start(i) <= this.v.currentTime + 0.1 && b.end(i) >= this.v.currentTime) return b.end(i) - this.v.currentTime;
      return 0;
    }
    bufferedEnd() {
      const b = this.v.buffered;
      return b.length === 0 ? 0 : b.end(b.length - 1);
    }
    front() { this.v.style.zIndex = String(++z); }
    unload() {
      this.hls?.destroy();
      this.hls = null;
      this.v.removeAttribute('src');
      this.v.load();
      this.v.remove();
      this.v = null;
    }
  }

  function playing(slot, timeoutMs = 30000) {
    return new Promise((r) => {
      const t = setTimeout(() => r(null), timeoutMs);
      slot.v.addEventListener('playing', () => { clearTimeout(t); r({ t: now(), pos: slot.v.currentTime }); }, { once: true });
    });
  }

  // Resolves when the step reaches its end: natural `ended`, an out-point stop, an error or a long stall.
  function waitEnd(slot, step, stop) {
    return new Promise((resolveEnd) => {
      const v = slot.v;
      let done = false;
      const finish = (kind) => {
        if (done) return;
        done = true;
        const tEnd = now();
        clearInterval(stallTimer);
        resolveEnd({ kind, tEnd, posAtEnd: v.currentTime, duration: v.duration });
      };
      slot.endHandlers.push((reason) => finish(reason));
      let lastPos = -1;
      let lastChange = now();
      const stallTimer = setInterval(() => {
        if (slot.waiting.since !== null && now() - slot.waiting.since > 15000) finish('stall15s');
        if (v.currentTime !== lastPos) { lastPos = v.currentTime; lastChange = now(); }
        else if (!v.paused && !v.ended && now() - lastChange > 15000) finish('stuck15s');
      }, 250);
      if (step.to === null) {
        v.addEventListener('ended', () => finish('ended'), { once: true });
        return;
      }
      if (stop === 'timeupdate') {
        const on = () => {
          if (v.currentTime >= step.to) { v.pause(); v.removeEventListener('timeupdate', on); finish('out'); }
        };
        v.addEventListener('timeupdate', on);
        return;
      }
      // rVFC timer: from the presented frame, wait the remaining media time and pause right at the out-point.
      // Where rVFC stays silent (WebKit with MSE), timeupdate takes over and the kind says so.
      let armed = false;
      const fallback = () => {
        const stale = slot.lastFrame === null || now() - slot.lastFrame.at > 500;
        if (!armed && stale && v.currentTime >= step.to) { armed = true; v.pause(); v.removeEventListener('timeupdate', fallback); finish('out-timeupdate-fallback'); }
      };
      v.addEventListener('timeupdate', fallback);
      const w = (m) => {
        const remain = step.to - m.mediaTime;
        if (armed || remain > 0.5) return;
        armed = true;
        slot.frameWaiters = slot.frameWaiters.filter((x) => x !== w);
        const ms = Math.max(0, remain * 1000 - (now() - m.expectedDisplayTime));
        setTimeout(() => { v.pause(); finish('out'); }, ms);
      };
      slot.frameWaiters.push(w);
    });
  }

  // Resolves when it is time to preload the next step.
  function waitLead(slot, step, lead, delayed) {
    return new Promise((r) => {
      const v = slot.v;
      const endPos = () => (step.to ?? v.duration);
      const check = () => {
        if (!slot.v) { clearInterval(t); return r(null); }
        const remain = endPos() - v.currentTime;
        if (delayed) {
          if (slot.bufferedEnd() >= endPos() - 0.1 || remain <= 2) { clearInterval(t); r({ remain, reason: remain <= 2 ? 'remain2s' : 'buffered' }); }
        } else if (remain <= lead) { clearInterval(t); r({ remain, reason: 'lead' }); }
      };
      const t = setInterval(check, 50);
      check();
    });
  }

  async function sessionState(token, id) {
    const r = await api(token, 'GET', `/api/v1/sessions/${id}`);
    return r.status === 200 ? `${r.body.state}${r.body.endReason ? '/' + r.body.endReason : ''}` : `http ${r.status}`;
  }

  // steps: [{ itemId, label, from, to|null }]; preload: { lead, device: 'same'|'second', delayed } or null;
  // stop: 'timeupdate'|'rvfc' for steps with `to`. tokens: [device1, device2].
  async function chain({ steps, preload, stop, tokens }) {
    for (const v of document.querySelectorAll('video')) v.remove();
    const sessions = [];
    window.spike.sessions = sessions;
    const out = [];
    let tokenIndex = 0;
    const tRequest = now();
    let d = await decide(tokens[0], steps[0].itemId, steps[0].from);
    sessions.push({ id: d.sessionId, token: 0 });
    let cur = new Slot();
    cur.front();
    await cur.load(d, steps[0].from);
    const pl = playing(cur);
    const ffP = cur.firstFrameAfter(now(), 3000);
    const faP = cur.firstAdvance();
    await cur.v.play().catch((e) => cur.errors.push(`play() ${e.name}`));
    const [pg, ff, fa] = await Promise.all([pl, ffP, faP]);
    out.push({ label: steps[0].label, mode: d.mode, from: steps[0].from, startPositionTicks: Number(d.startPositionTicks), tuneIn: { requestToPlayingMs: pg === null ? null : pg.t - tRequest, posAtPlaying: pg?.pos ?? null, firstFrame: ff === null ? null : { mediaTime: ff.mediaTime, msAfterRequest: ff.at - tRequest }, firstAdvance: fa === null ? null : { pos: fa.pos, msAfterRequest: fa.at - tRequest } } });
    let curSession = sessions[0];
    for (let i = 0; i < steps.length; i++) {
      const step = steps[i];
      const next = steps[i + 1];
      const rec = out[i];
      const endP = waitEnd(cur, step, stop);
      let preloadP = null;
      if (next && preload) {
        preloadP = waitLead(cur, step, preload.lead, preload.delayed).then(async (lead) => {
          const p = { remainAtDecide: lead?.remain ?? null, reason: lead?.reason ?? null, bufferedAheadAtDecide: cur.v ? cur.bufferedAhead() : null };
          tokenIndex = preload.device === 'second' ? 1 - curSession.token : 0;
          const tDecide = now();
          const nd = await decide(tokens[tokenIndex], next.itemId, next.from);
          const s = { id: nd.sessionId, token: tokenIndex };
          sessions.push(s);
          p.prevSessionAfterDecide = await sessionState(tokens[curSession.token], curSession.id);
          const slot = new Slot();
          await slot.load(nd, next.from);
          p.readyOk = await slot.ready();
          p.tDecide = tDecide;
          p.tReady = now();
          return { slot, decision: nd, session: s, info: p };
        });
      }
      const end = await endP;
      rec.end = { kind: end.kind, posAtEnd: end.posAtEnd, duration: end.duration };
      if (step.to !== null) {
        // Let the last frame after pause() reach the screen before reading it.
        await delay(150);
        rec.end.lastFrame = cur.lastFrame?.mediaTime ?? null;
      }
      rec.waiting = { count: cur.waiting.count, ms: Math.round(cur.waiting.ms) };
      rec.errors = [...cur.errors];
      rec.earlyEnd = step.to === null ? (end.kind !== 'ended' || end.posAtEnd < end.duration - 0.5) : !end.kind.startsWith('out');
      if (!next) {
        rec.sessionAtEnd = await sessionState(tokens[curSession.token], curSession.id);
        cur.unload();
        break;
      }
      let nxt;
      let decision;
      let info = null;
      if (preloadP) {
        const pre = await preloadP;
        nxt = pre.slot;
        decision = pre.decision;
        info = pre.info;
        info.readyBeforeEndMs = end.tEnd - info.tReady;
        info.decideBeforeEndMs = end.tEnd - info.tDecide;
        delete info.tReady;
        delete info.tDecide;
        curSession = pre.session;
      } else {
        decision = await decide(tokens[0], next.itemId, next.from);
        curSession = { id: decision.sessionId, token: 0 };
        sessions.push(curSession);
        nxt = new Slot();
        await nxt.load(decision, next.from);
      }
      rec.preload = info;
      nxt.front();
      const pl2 = playing(nxt);
      const ffP2 = nxt.firstFrameAfter(now(), 3000);
      const faP2 = nxt.firstAdvance();
      await nxt.v.play().catch((e) => nxt.errors.push(`play() ${e.name}`));
      const [pg2, ff2, fa2] = await Promise.all([pl2, ffP2, faP2]);
      out.push({ label: next.label, mode: decision.mode, from: next.from, startPositionTicks: Number(decision.startPositionTicks), gapMs: pg2 === null ? null : pg2.t - end.tEnd, gapFrameMs: ff2 === null ? null : ff2.at - end.tEnd, gapAdvanceMs: fa2 === null ? null : fa2.at - end.tEnd, firstFrame: ff2?.mediaTime ?? null, posAtPlaying: pg2?.pos ?? null, firstAdvancePos: fa2?.pos ?? null });
      cur.unload();
      cur = nxt;
    }
    return { steps: out, sessions };
  }

  function dump() {
    return [...document.querySelectorAll('video')].map((v) => ({ t: v.currentTime, d: v.duration, readyState: v.readyState, paused: v.paused, ended: v.ended, buffered: [...Array(v.buffered.length).keys()].map((i) => [v.buffered.start(i), v.buffered.end(i)]), error: v.error?.code ?? null }));
  }

  window.spike = { chain, dump, sessions: [] };
}

const PAGE = '<!doctype html><meta charset="utf-8"><title>m6 stitching</title>'
  + '<style>body{margin:0;background:#000}video{position:absolute;left:0;top:0;width:640px;height:360px;background:#000}</style>'
  + '<script src="/spike/hls.js"></script><script src="/spike/page.js"></script>';

const median = (xs) => {
  const v = xs.filter((x) => typeof x === 'number' && Number.isFinite(x)).sort((a, b) => a - b);
  if (v.length === 0) return null;
  const m = Math.floor(v.length / 2);
  return v.length % 2 ? v[m] : (v[m - 1] + v[m]) / 2;
};
const fmt = (x, digits = 0) => (x === null || x === undefined ? '-' : Number(x).toFixed(digits));
const range = (xs, digits = 0) => {
  const v = xs.filter((x) => typeof x === 'number' && Number.isFinite(x));
  return v.length === 0 ? '-' : `${fmt(Math.min(...v), digits)}..${fmt(Math.max(...v), digits)}`;
};

async function cleanupSessions(sessions, tokens) {
  for (const s of sessions) await fetch(new URL(`api/v1/sessions/${s.id}`, base), { method: 'DELETE', headers: { authorization: `Bearer ${tokens[s.token]}` } }).catch(() => undefined);
}

const failures = [];
let currentBrowser = '';
// A chain that hangs (no `ended`, no error) is abandoned after chainTimeoutMs: the video state is dumped, the page
// reloaded and the run counted as failed, so one bad run does not stop the whole spike.
const chainTimeoutMs = 240_000;
async function runChain(page, devices, spec, what) {
  const tokens = [await devices[0].token(), await devices[1].token()];
  let timer;
  const timeout = new Promise((r) => { timer = setTimeout(() => r(null), chainTimeoutMs); });
  const result = await Promise.race([page.evaluate((s) => window.spike.chain(s), { ...spec, tokens }).catch((e) => ({ error: String(e.message ?? e) })), timeout]);
  clearTimeout(timer);
  if (result !== null && !result.error) {
    await cleanupSessions(result.sessions, tokens);
    return result.steps;
  }
  const dump = await page.evaluate(() => ({ videos: window.spike.dump(), sessions: window.spike.sessions })).catch((e) => ({ error: String(e) }));
  failures.push({ what: `${currentBrowser} ${what}`, error: result?.error ?? `no result after ${chainTimeoutMs / 1000} s`, dump: dump.videos });
  console.log(`run failed: ${currentBrowser} ${what}: ${result?.error ?? 'timeout'}; videos ${JSON.stringify(dump.videos)}`);
  await cleanupSessions(dump.sessions ?? [], tokens);
  await page.reload();
  return null;
}

const tail = 11;
const step = (ids, key, from, to = null) => ({ itemId: ids[key], label: key, from, to });

async function experimentTunein(page, devices, ids, log) {
  const rows = [];
  for (const key of ['dpA', 'rxC']) {
    for (const offset of [0, 17, 61]) {
      for (let r = 0; r < runs; r++) {
        const got = await runChain(page, devices, { steps: [step(ids, key, offset, offset + 3)], preload: null, stop: 'timeupdate' }, `tunein ${key} @${offset}`);
        if (!got) continue;
        const [s] = got;
        rows.push({ key, offset, ...s });
        log(`tunein ${key} @${offset}s run ${r + 1}: playing after ${fmt(s.tuneIn.requestToPlayingMs)} ms, pos ${fmt(s.tuneIn.posAtPlaying, 3)}, first frame ${fmt(s.tuneIn.firstFrame?.mediaTime, 3)}`);
      }
    }
  }
  return rows;
}

const transitions = [['dpA', 'dpB', 'direct play -> direct play'], ['rxC', 'rxD', 'remux -> remux'], ['dpA', 'rxC', 'direct play -> remux'], ['rxC', 'dpA', 'remux -> direct play']];

async function experimentGaps(page, devices, ids, log) {
  const rows = [];
  for (const [a, b, name] of transitions) {
    for (const pre of [false, true]) {
      for (let r = 0; r < runs; r++) {
        const steps = await runChain(page, devices, { steps: [step(ids, a, itemSeconds - tail), step(ids, b, 0, 2)], preload: pre ? { lead: 10, device: 'same', delayed: false } : null, stop: 'timeupdate' }, `gap ${name} preload=${pre}`);
        if (!steps) continue;
        rows.push({ name, preload: pre, first: steps[0], second: steps[1] });
        log(`gap ${name} preload=${pre} run ${r + 1}: ${fmt(steps[1].gapMs)} ms (frame ${fmt(steps[1].gapFrameMs)} ms, advance ${fmt(steps[1].gapAdvanceMs)} ms), item 1 ${steps[0].end.kind} at ${fmt(steps[0].end.posAtEnd, 2)}${steps[0].errors.length ? ' errors ' + steps[0].errors.join('; ') : ''}${pre ? ' prev session ' + steps[0].preload?.prevSessionAfterDecide : ''}`);
      }
    }
  }
  return rows;
}

async function experimentFiller(page, devices, ids, log) {
  const rows = [];
  for (const pre of [false, true]) {
    for (let r = 0; r < runs; r++) {
      const steps = await runChain(page, devices, {
        steps: [step(ids, 'dpA', itemSeconds - tail), step(ids, 'f1', 0), step(ids, 'f2', 0), step(ids, 'f3', 0), step(ids, 'rxC', 0, 2)],
        preload: pre ? { lead: 10, device: 'same', delayed: false } : null, stop: 'timeupdate',
      }, `filler preload=${pre}`);
      if (!steps) continue;
      rows.push({ preload: pre, steps });
      log(`filler preload=${pre} run ${r + 1}: gaps ${steps.slice(1).map((s) => fmt(s.gapMs)).join(', ')} ms; fillers ended ${steps.slice(1, 4).map((s) => `${s.end.kind}@${fmt(s.end.posAtEnd, 2)}`).join(', ')}`);
    }
  }
  return rows;
}

const outPoint = 13.3;
async function experimentMidroll(page, devices, ids, log) {
  const rows = [];
  for (const key of ['dpA', 'rxC']) {
    for (const stop of ['timeupdate', 'rvfc']) {
      for (let r = 0; r < runs; r++) {
        const steps = await runChain(page, devices, { steps: [step(ids, key, outPoint - 4, outPoint), step(ids, 'f1', 0), step(ids, key, outPoint, outPoint + 2)], preload: null, stop }, `midroll ${key} ${stop}`);
        if (!steps) continue;
        const [first, , resumed] = steps;
        const lastEnd = first.end.lastFrame === null ? null : first.end.lastFrame + 1 / fps;
        const overlap = lastEnd === null || resumed.firstFrame === null ? null : lastEnd - resumed.firstFrame;
        const overlapPos = resumed.posAtPlaying === null ? null : first.end.posAtEnd - resumed.posAtPlaying;
        rows.push({ key, stop, first, resumed, overlap, overlapPos, fillerGap: steps[1].gapMs });
        log(`midroll ${key} ${stop} run ${r + 1}: paused at ${fmt(first.end.posAtEnd, 3)}, last frame ${fmt(first.end.lastFrame, 3)}, resumed first frame ${fmt(resumed.firstFrame, 3)} (pos ${fmt(resumed.posAtPlaying, 3)}), overlap ${fmt(overlap, 3)} s (by currentTime ${fmt(overlapPos, 3)} s), end kind ${first.end.kind}`);
      }
    }
  }
  return rows;
}

async function experimentSession(page, devices, ids, log) {
  const rows = [];
  const n = Math.max(1, Math.ceil(runs / 2));
  const variants = [
    ['same device, lead 10 s', { lead: 10, device: 'same', delayed: false }, tail],
    ['same device, lead 45 s', { lead: 45, device: 'same', delayed: false }, 50],
    ['second device, lead 45 s', { lead: 45, device: 'second', delayed: false }, 50],
    ['same device, delayed decide', { lead: 0, device: 'same', delayed: true }, 50],
  ];
  for (const [a, b, name] of transitions.slice(0, 2)) {
    for (const [variant, preload, from] of variants) {
      for (let r = 0; r < n; r++) {
        const steps = await runChain(page, devices, { steps: [step(ids, a, itemSeconds - from), step(ids, b, 0, 2)], preload, stop: 'timeupdate' }, `session ${name} / ${variant}`);
        if (!steps) continue;
        rows.push({ name, variant, first: steps[0], second: steps[1] });
        const p = steps[0].preload;
        log(`session ${name} / ${variant} run ${r + 1}: decide at remain ${fmt(p?.remainAtDecide, 1)} s (${p?.reason}), buffered ahead ${fmt(p?.bufferedAheadAtDecide, 1)} s, prev session ${p?.prevSessionAfterDecide}, item 1 ${steps[0].end.kind} at ${fmt(steps[0].end.posAtEnd, 2)}/${fmt(steps[0].end.duration, 2)}, errors [${steps[0].errors.join('; ')}], gap ${fmt(steps[1].gapMs)} ms`);
      }
    }
  }
  return rows;
}

function printTables(all) {
  const lines = [];
  const p = (s = '') => lines.push(s);
  for (const [browser, res] of Object.entries(all)) {
    p(`## ${browser}`);
    if (res.tunein) {
      p('');
      p('### Tune-in: planned vs real position (median of runs; real = first presented frame, rVFC mediaTime)');
      p('| mode | offset s | request -> playing ms | position at playing s | first frame s | first frame - offset s | wall-clock planned at first frame - real s | request -> first currentTime advance ms |');
      p('|---|---|---|---|---|---|---|---|');
      for (const key of ['dpA', 'rxC']) {
        for (const offset of [0, 17, 61]) {
          const rs = res.tunein.filter((x) => x.key === key && x.offset === offset);
          const ffm = rs.map((x) => x.tuneIn.firstFrame?.mediaTime);
          const behind = rs.map((x) => (x.tuneIn.firstFrame ? offset + x.tuneIn.firstFrame.msAfterRequest / 1000 - x.tuneIn.firstFrame.mediaTime : null));
          p(`| ${rs[0]?.mode} | ${offset} | ${fmt(median(rs.map((x) => x.tuneIn.requestToPlayingMs)))} (${range(rs.map((x) => x.tuneIn.requestToPlayingMs))}) | ${fmt(median(rs.map((x) => x.tuneIn.posAtPlaying)), 3)} | ${fmt(median(ffm), 3)} (${range(ffm, 3)}) | ${fmt(median(ffm.map((f) => (f === undefined ? null : f - offset))), 3)} | ${fmt(median(behind), 3)} (${range(behind, 3)}) | ${fmt(median(rs.map((x) => x.tuneIn.firstAdvance?.msAfterRequest)))} |`);
        }
      }
    }
    if (res.gaps) {
      p('');
      p('### Gaps: end of item 1 -> first `playing` of item 2 (ms, median, min..max)');
      p('| transition | without preload | with preload (lead 10 s, same device) | first frame (rVFC) w/o / with | first currentTime advance w/o / with | item 1 cut short (w/o / with) | errors item 1 with preload |');
      p('|---|---|---|---|---|---|---|');
      for (const [, , name] of transitions) {
        const no = res.gaps.filter((x) => x.name === name && !x.preload);
        const yes = res.gaps.filter((x) => x.name === name && x.preload);
        const errs = [...new Set(yes.flatMap((x) => x.first.errors))].join('; ') || 'none';
        p(`| ${name} | ${fmt(median(no.map((x) => x.second.gapMs)))} (${range(no.map((x) => x.second.gapMs))}) | ${fmt(median(yes.map((x) => x.second.gapMs)))} (${range(yes.map((x) => x.second.gapMs))}) | ${fmt(median(no.map((x) => x.second.gapFrameMs)))} / ${fmt(median(yes.map((x) => x.second.gapFrameMs)))} | ${fmt(median(no.map((x) => x.second.gapAdvanceMs)))} / ${fmt(median(yes.map((x) => x.second.gapAdvanceMs)))} | ${no.filter((x) => x.first.earlyEnd).length}/${no.length} / ${yes.filter((x) => x.first.earlyEnd).length}/${yes.length} | ${errs} |`);
      }
    }
    if (res.filler) {
      p('');
      p('### Filler chain: item A (direct play) -> 3 x 5 s fillers (direct play) -> item C (remux); gap per boundary in ms (median)');
      p('| preload | A->F1 | F1->F2 | F2->F3 | F3->C | sum of gaps | fillers cut short | filler preload ready before its predecessor ended (ms, median) |');
      p('|---|---|---|---|---|---|---|---|');
      for (const pre of [false, true]) {
        const rs = res.filler.filter((x) => x.preload === pre);
        const g = (i) => rs.map((x) => x.steps[i].gapMs);
        const sum = rs.map((x) => x.steps.slice(1).reduce((a, s) => a + (s.gapMs ?? 0), 0));
        const cut = rs.reduce((a, x) => a + x.steps.slice(1, 4).filter((s) => s.earlyEnd).length, 0);
        const ready = rs.flatMap((x) => x.steps.slice(0, 4).map((s) => s.preload?.readyBeforeEndMs));
        p(`| ${pre ? 'yes' : 'no'} | ${fmt(median(g(1)))} | ${fmt(median(g(2)))} | ${fmt(median(g(3)))} | ${fmt(median(g(4)))} | ${fmt(median(sum))} (${range(sum)}) | ${cut}/${rs.length * 3} | ${pre ? `${fmt(median(ready))} (${range(ready)})` : '-'} |`);
      }
    }
    if (res.midroll) {
      p('');
      p(`### Mid-roll: out-point ${outPoint} s (keyframes every 2 s), filler, resume at in-point ${outPoint} s (median; seconds)`);
      p('| mode | stop by (end kinds) | paused at (currentTime) | last presented frame | resumed: position at playing | resumed: first frame | overlap by frames (+ repeated, - skipped) | overlap by currentTime | gap out -> filler ms | gap filler -> resume ms |');
      p('|---|---|---|---|---|---|---|---|---|---|');
      for (const key of ['dpA', 'rxC']) {
        for (const stop of ['timeupdate', 'rvfc']) {
          const rs = res.midroll.filter((x) => x.key === key && x.stop === stop);
          const ov = rs.map((x) => x.overlap);
          p(`| ${rs[0]?.first.mode} | ${stop} (${[...new Set(rs.map((x) => x.first.end.kind))].join(', ')}) | ${fmt(median(rs.map((x) => x.first.end.posAtEnd)), 3)} (${range(rs.map((x) => x.first.end.posAtEnd), 3)}) | ${fmt(median(rs.map((x) => x.first.end.lastFrame)), 3)} (${range(rs.map((x) => x.first.end.lastFrame), 3)}) | ${fmt(median(rs.map((x) => x.resumed.posAtPlaying)), 3)} | ${fmt(median(rs.map((x) => x.resumed.firstFrame)), 3)} (${range(rs.map((x) => x.resumed.firstFrame), 3)}) | ${fmt(median(ov), 3)} (${range(ov, 3)}) | ${fmt(median(rs.map((x) => x.overlapPos)), 3)} (${range(rs.map((x) => x.overlapPos), 3)}) | ${fmt(median(rs.map((x) => x.fillerGap)))} | ${fmt(median(rs.map((x) => x.resumed.gapMs)))} |`);
        }
      }
    }
    if (res.session) {
      p('');
      p('### Preloading vs one open session per device (decide for item 2 while item 1 plays)');
      p('| transition | variant | runs | remain at decide s | buffered ahead at decide s | item 1 session after decide | item 1 end (kind@pos/duration) | item 1 errors | gap to playing / first currentTime advance ms |');
      p('|---|---|---|---|---|---|---|---|---|');
      const keys = [...new Set(res.session.map((x) => `${x.name}|${x.variant}`))];
      for (const k of keys) {
        const rs = res.session.filter((x) => `${x.name}|${x.variant}` === k);
        const [name, variant] = k.split('|');
        p(`| ${name} | ${variant} | ${rs.length} | ${rs.map((x) => fmt(x.first.preload?.remainAtDecide, 1)).join(', ')} | ${rs.map((x) => fmt(x.first.preload?.bufferedAheadAtDecide, 1)).join(', ')} | ${[...new Set(rs.map((x) => x.first.preload?.prevSessionAfterDecide))].join(', ')} | ${rs.map((x) => `${x.first.end.kind}@${fmt(x.first.end.posAtEnd, 1)}/${fmt(x.first.end.duration, 1)}`).join(', ')} | ${[...new Set(rs.flatMap((x) => x.first.errors))].join('; ') || 'none'} | ${rs.map((x) => `${fmt(x.second.gapMs)}/${fmt(x.second.gapAdvanceMs)}`).join(', ')} |`);
      }
    }
    p('');
  }
  return lines.join('\n');
}

const tmp = mkdtempSync(join(os.tmpdir(), 'snugshelf-m6-stitching-'));
let server = null;
async function shutdown() {
  if (server && server.exitCode === null) {
    const exited = new Promise((r) => server.once('exit', r));
    server.kill('SIGTERM');
    await Promise.race([exited, new Promise((r) => setTimeout(r, 10_000))]);
    if (server.exitCode === null) server.kill('SIGKILL');
  }
  rmSync(tmp, { recursive: true, force: true });
}
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => { void shutdown().then(() => process.exit(130)); });

try {
  const t0 = Date.now();
  const log = (s) => console.log(`[${((Date.now() - t0) / 1000).toFixed(0).padStart(4)} s] ${s}`);
  const ffv = spawnSync(ffmpeg, ['-version'], { encoding: 'utf8' }).stdout?.split('\n')[0] ?? 'unknown';
  log(`machine: ${os.cpus()[0]?.model} ${cores} cores, ${memGb} GB, ${os.type()} ${os.release()} ${os.arch()}, cap ${cap}`);
  log(`ffmpeg: ${ffv}; playwright ${playwrightVersion}; hls.js ${hlsVersion}`);
  const mediaDir = join(tmp, 'media');
  makeMedia(mediaDir);
  log('media generated');
  const port = await freePort();
  base = `http://127.0.0.1:${port}/`;
  server = startServer(join(tmp, 'server'), port);
  await waitReady(server);
  await call('POST', 'api/v1/setup', { setupToken, ...adminUser });
  const devices = [new Device('spike-device-1'), new Device('spike-device-2')];
  const adminToken = await devices[0].login();
  await devices[1].login();
  const ids = await prepareLibrary(mediaDir, adminToken);
  log('server ready, library scanned');

  const pageJs = `(${pageMain.toString()})();`;
  const all = {};
  const versions = {};
  for (const name of browsers) {
    const type = { chromium, webkit }[name];
    if (!type) throw new Error(`unknown browser ${name}`);
    currentBrowser = name;
    const browser = await type.launch();
    versions[name] = browser.version();
    log(`${name} ${versions[name]}`);
    const context = await browser.newContext({ viewport: { width: 1280, height: 720 } });
    const page = await context.newPage();
    await page.route(`${base}spike/page.html`, (r) => r.fulfill({ contentType: 'text/html', body: PAGE }));
    await page.route(`${base}spike/hls.js`, (r) => r.fulfill({ contentType: 'text/javascript', body: hlsJs }));
    await page.route(`${base}spike/page.js`, (r) => r.fulfill({ contentType: 'text/javascript', body: pageJs }));
    page.on('pageerror', (e) => log(`${name} page error: ${e.message}`));
    await page.goto(`${base}spike/page.html`);
    page.setDefaultTimeout(180_000);
    const res = {};
    const runners = { tunein: experimentTunein, gaps: experimentGaps, filler: experimentFiller, midroll: experimentMidroll, session: experimentSession };
    for (const e of experiments) {
      const tE = Date.now();
      res[e] = await runners[e](page, devices, ids, (s) => log(`${name} ${s}`));
      log(`${name} ${e} done in ${((Date.now() - tE) / 1000).toFixed(0)} s`);
    }
    all[`${name} ${versions[name]}`] = res;
    await browser.close();
  }
  console.log('');
  console.log(`# m6-stitching results (${new Date().toISOString().slice(0, 10)})`);
  console.log(`machine: ${os.cpus()[0]?.model}, ${cores} cores, ${memGb} GB, ${os.type()} ${os.release()} ${os.arch()}; ${ffv}; playwright ${playwrightVersion}; hls.js ${hlsVersion}; browsers ${Object.entries(versions).map(([k, v]) => `${k} ${v}`).join(', ')}; runs ${runs}`);
  console.log('');
  console.log(printTables(all));
  if (failures.length) {
    console.log('## Failed runs');
    for (const f of failures) console.log(`- ${f.what}: ${f.error}; videos ${JSON.stringify(f.dump)}`);
  }
  if (jsonOut) writeFileSync(jsonOut, JSON.stringify({ versions, runs, all }, null, 2));
  log(`total ${((Date.now() - t0) / 1000).toFixed(0)} s`);
} finally {
  await shutdown();
}
