// Spike M6 S1 "shared live HLS" (plan 2026-12-01-m6-spikes, task T1; result in tools/spikes/m6-livehls.md).
// A Node spike server plays a channel schedule from a channel epoch: one FFmpeg per program (input seek to the
// in-point, -t to the out-point), paced to wall clock, into one fMP4 output profile, served as a sliding-window
// live playlist. Variant A: continuous timeline with one shared init.mp4. Variant B: EXT-X-DISCONTINUITY plus
// EXT-X-MAP per program. Playwright drives hls.js in Chromium and WebKit; a CPU matrix runs FFmpeg unpaced.
//
// Setup (once per worktree, from the repo root):
//   cd web && npm ci && npx playwright install chromium webkit && cd ..
//   FFmpeg: jellyfin-ffmpeg (tools/install-jellyfin-ffmpeg.sh, Linux) or `ffmpeg` on PATH; FFMPEG=<path> overrides.
//   SPIKE_DIR=<temp folder outside the repo> (default: <os temp>/snugshelf-m6-livehls). Results: $SPIKE_DIR/results.
// Run (from the repo root; runtime of the reference run of 2026-12-01, macOS / Linux container, in brackets):
//   node tools/spikes/m6-livehls.mjs media                      sources + real clip download       (~0.5 min)
//   node tools/spikes/m6-livehls.mjs cpu                        CPU matrix unpaced + loudness       (~3 / ~7 min)
//   node tools/spikes/m6-livehls.mjs lead                       FFmpeg start lead and burst         (~2 / ~3.5 min)
//   node tools/spikes/m6-livehls.mjs initcheck                  init.mp4 byte identity per program  (~0.2 min)
//   node tools/spikes/m6-livehls.mjs restart <A|B>              cold restart, 2 viewers, disk use   (~2.5 min)
//   node tools/spikes/m6-livehls.mjs browser <chromium|webkit> <A|B|Amismatch|Ashift|Bshift>
//                                    stalls at 6 boundaries, A/V, two viewers, 30 s pause        (~3.3 min)
//                                    (WINDOWS=2 or WINDOWS=5 runs one window only)
//   node tools/spikes/m6-livehls.mjs tunein <chromium|webkit> <A|B>  tune-in offset, 4 modes x 3  (~3.5 / ~4 min)
//   node tools/spikes/m6-livehls.mjs linux      cpu, lead, initcheck, WebKit browser and tunein runs in ONE
//                                    container on Docker context docker-host (LINUX_CMDS overrides) (~30 min)
//   node tools/spikes/m6-livehls.mjs serve                      Safari check server (until Ctrl-C)
//   node tools/spikes/m6-livehls.mjs all                        all of the above except serve        (~75 min)
// Env: AHEAD (s the server encodes ahead of the wall clock, default 18), LEAD (s the next program's FFmpeg starts
// before it is due, default 3), IDLE (s without a request until FFmpeg stops, default 60), PORT, HOST (serve only).
import http from 'node:http';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import crypto from 'node:crypto';
import { spawn, spawnSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');
const isRepo = fs.existsSync(path.join(repo, 'web', 'package.json'));
const SPIKE_DIR = path.resolve(process.env.SPIKE_DIR ?? path.join(os.tmpdir(), 'snugshelf-m6-livehls'));
if (isRepo && (SPIKE_DIR + path.sep).startsWith(repo + path.sep)) {
  console.error('SPIKE_DIR must be outside the repo');
  process.exit(2);
}
const MEDIA = path.join(SPIKE_DIR, 'media');
const RESULTS = path.join(SPIKE_DIR, 'results');
const PW_PATH = process.env.PW_PATH ?? path.join(repo, 'web', 'node_modules', 'playwright');
const HLSJS = process.env.HLSJS ?? path.join(repo, 'web', 'node_modules', 'hls.js', 'dist', 'hls.min.js');
const SEG = 6;
const WINDOW = 6;
const KEEP = 2;
const AHEAD = Number(process.env.AHEAD ?? 18);
const LEAD = Number(process.env.LEAD ?? 3);
const IDLE = Number(process.env.IDLE ?? 60);
const OUT_W = 1920;
const OUT_H = 1080;
const OUT_FPS = 25;
const linux = process.platform === 'linux';

// Real-content clip: Sintel trailer (480p), (c) Blender Foundation | durian.blender.org, CC BY 3.0.
const REAL_URL = 'https://download.blender.org/durian/trailer/sintel_trailer-480p.mp4';
const REAL_SHA256 = 'b670602fa00934ca27c4351bb0efe7ea7a07fae57284e44226025eeed7c51254';

// ---------------------------------------------------------------- machine, resource cap, FFmpeg features
function readFile(p) { try { return fs.readFileSync(p, 'utf8'); } catch { return null; } }
function machine() {
  let cores = os.cpus().length;
  let mem = os.totalmem();
  if (linux) {
    const cpuMax = readFile('/sys/fs/cgroup/cpu.max')?.trim().split(/\s+/);
    if (cpuMax && cpuMax[0] !== 'max') cores = Math.min(cores, Math.max(1, Math.floor(+cpuMax[0] / +cpuMax[1])));
    const memMax = readFile('/sys/fs/cgroup/memory.max')?.trim();
    if (memMax && memMax !== 'max') mem = Math.min(mem, +memMax);
  } else {
    const n = spawnSync('sysctl', ['-n', 'hw.ncpu'], { encoding: 'utf8' }).stdout?.trim();
    if (n) cores = +n;
    const m = spawnSync('sysctl', ['-n', 'hw.memsize'], { encoding: 'utf8' }).stdout?.trim();
    if (m) mem = +m;
  }
  let osName = `${os.type()} ${os.release()}`;
  if (linux) {
    const rel = readFile('/etc/os-release');
    const pretty = rel && /PRETTY_NAME="([^"]+)"/.exec(rel);
    if (pretty) osName = `${pretty[1]} (kernel ${os.release()})`;
  } else {
    const v = spawnSync('sw_vers', ['-productVersion'], { encoding: 'utf8' }).stdout?.trim();
    if (v) osName = `macOS ${v}`;
  }
  return {
    cpu: os.cpus()[0]?.model?.trim() ?? 'unknown', arch: os.arch(), cores, memGiB: +(mem / 2 ** 30).toFixed(1),
    capCores: Math.max(1, Math.floor(0.8 * cores)), capMemGiB: +(Math.floor(0.8 * mem) / 2 ** 30).toFixed(1), os: osName,
  };
}
const MACHINE = machine();
const FFMPEG = process.env.FFMPEG ?? (fs.existsSync('/usr/lib/jellyfin-ffmpeg/ffmpeg') ? '/usr/lib/jellyfin-ffmpeg/ffmpeg' : 'ffmpeg');
const FFPROBE = process.env.FFPROBE ?? (FFMPEG.endsWith('ffmpeg') && FFMPEG.includes('/') ? FFMPEG.replace(/ffmpeg$/, 'ffprobe') : 'ffprobe');
function ffFeatures() {
  const v = spawnSync(FFMPEG, ['-hide_banner', '-version'], { encoding: 'utf8' });
  if (v.status !== 0) { console.error(`FFmpeg not found: ${FFMPEG}`); process.exit(2); }
  const filters = new Set(spawnSync(FFMPEG, ['-hide_banner', '-filters'], { encoding: 'utf8' }).stdout
    .split('\n').map((l) => l.trim().split(/\s+/)[1]).filter(Boolean));
  const encoders = spawnSync(FFMPEG, ['-hide_banner', '-encoders'], { encoding: 'utf8' }).stdout;
  return {
    version: v.stdout.split('\n')[0].replace(/ Copyright.*$/, ''),
    drawtext: filters.has('drawtext'), subtitles: filters.has('subtitles'), zscale: filters.has('zscale'),
    tonemapx: filters.has('tonemapx'), tonemap: filters.has('tonemap'), x265: /libx265/.test(encoders),
  };
}
const FF = ffFeatures();
// One FFmpeg runs alone in cpu/lead; at a program boundary two run at once, so each gets half of the cap.
const THREADS_ALONE = Math.min(4, MACHINE.capCores);
const THREADS_PAIR = Math.max(1, Math.min(4, Math.floor(MACHINE.capCores / 2)));
function tonemapFilter() {
  if (FF.tonemapx) return 'tonemapx=tonemap=bt2390:desat=0:peak=100:t=bt709:m=bt709:p=bt709:format=yuv420p';
  if (FF.zscale && FF.tonemap) return 'zscale=t=linear:npl=100,format=gbrpf32le,zscale=p=bt709,tonemap=tonemap=hable:desat=0,zscale=t=bt709:m=bt709:r=tv,format=yuv420p';
  return null;
}
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const median = (a) => { if (!a.length) return null; const s = [...a].sort((x, y) => x - y); const m = s.length >> 1; return s.length % 2 ? s[m] : (s[m - 1] + s[m]) / 2; };
const r1 = (x) => (x == null ? null : Math.round(x * 10) / 10);
const r3 = (x) => (x == null ? null : Math.round(x * 1000) / 1000);
function saveResult(name, data) {
  fs.mkdirSync(RESULTS, { recursive: true });
  const file = path.join(RESULTS, `${name}-${process.platform}.json`);
  fs.writeFileSync(file, JSON.stringify({ date: new Date().toISOString(), machine: MACHINE, ffmpeg: FF, ...data }, null, 2));
  console.log(`result: ${file}`);
}
function table(rows) {
  if (!rows.length) return;
  const cols = Object.keys(rows[0]);
  const w = cols.map((c) => Math.max(c.length, ...rows.map((r) => String(r[c] ?? '').length)));
  console.log(cols.map((c, i) => c.padEnd(w[i])).join('  '));
  for (const r of rows) console.log(cols.map((c, i) => String(r[c] ?? '').padEnd(w[i])).join('  '));
}

// ---------------------------------------------------------------- sources
const SOURCES = [
  { key: 'v2398', file: 'v2398_720p_stereo.mkv', label: 'H.264 23.976 fps 1280x720, AAC stereo 48 kHz, MKV', size: '1280x720', rate: '24000/1001', dur: 60, audio: [{ ch: 'stereo', rate: 48000, vol: 0, f: 440 }] },
  { key: 'v25', file: 'v25_1080p_51.mp4', label: 'H.264 25 fps 1920x1080, AAC 5.1 48 kHz, MP4', size: '1920x1080', rate: '25', dur: 50, audio: [{ ch: '5.1', rate: 48000, vol: -8, f: 330 }] },
  { key: 'v2997', file: 'v2997_1080p_441.mp4', label: 'H.264 29.97 fps 1920x1080, AAC stereo 44.1 kHz, MP4', size: '1920x1080', rate: '30000/1001', dur: 45, audio: [{ ch: 'stereo', rate: 44100, vol: 6, f: 550 }] },
  { key: 'vana', file: 'vana_576p_sar_noaudio.mkv', label: 'H.264 25 fps 720x576 SAR 64:45 (anamorphic 16:9), no audio, MKV', size: '720x576', sar: '64/45', rate: '25', dur: 40, audio: [] },
  { key: 'vhdr', file: 'vhdr_hevc10_pq.mkv', label: 'HEVC Main10 PQ (BT.2020) 23.976 fps 1920x1080, AAC stereo, MKV', size: '1920x1080', rate: '24000/1001', dur: 40, hdr: true, audio: [{ ch: 'stereo', rate: 48000, vol: 0, f: 440 }] },
  { key: 'vsrt', file: 'vsrt_720p.mkv', label: 'H.264 25 fps 1280x720, AAC stereo, SRT track, MKV', size: '1280x720', rate: '25', dur: 45, sub: 'srt', audio: [{ ch: 'stereo', rate: 48000, vol: 0, f: 440 }] },
  { key: 'vass', file: 'vass_720p.mkv', label: 'H.264 25 fps 1280x720, AAC stereo, ASS track, MKV', size: '1280x720', rate: '25', dur: 45, sub: 'ass', audio: [{ ch: 'stereo', rate: 48000, vol: 0, f: 440 }] },
  { key: 'vlang', file: 'vlang_1080p.mkv', label: 'H.264 25 fps 1920x1080, two AAC stereo tracks (eng, deu), MKV', size: '1920x1080', rate: '25', dur: 50, audio: [{ ch: 'stereo', rate: 48000, vol: 0, f: 440, lang: 'eng' }, { ch: 'stereo', rate: 48000, vol: -3, f: 880, lang: 'deu' }] },
  { key: 'filler', file: 'filler_1080p.mp4', label: 'H.264 25 fps 1920x1080, AAC stereo, MP4 (filler clip)', size: '1920x1080', rate: '25', dur: 10, audio: [{ ch: 'stereo', rate: 48000, vol: -4, f: 660 }] },
  { key: 'real', file: 'real_clip.mp4', label: 'Real content: H.264 24 fps 854x480, AAC stereo, MP4 (downloaded)', real: true },
];
const srcByKey = Object.fromEntries(SOURCES.map((s) => [s.key, s]));
const srcPath = (s) => path.join(MEDIA, s.file);
function srcAvailable(s) { return fs.existsSync(srcPath(s)); }

function runFf(args, what) {
  const r = spawnSync(FFMPEG, ['-hide_banner', '-loglevel', 'error', '-nostdin', '-y', ...args], { encoding: 'utf8' });
  if (r.status !== 0) throw new Error(`${what}: ${r.stderr.trim().split('\n').slice(-2).join(' ')}`);
}
function videoInput(s, clock) {
  const base = `size=${s.size}:rate=${s.rate}:duration=${s.dur}`;
  return clock
    ? ['-f', 'lavfi', '-i', `testsrc2=${base},drawtext=text='%{pts\\:hms}':x=40:y=40:fontsize=48:fontcolor=white:box=1:boxcolor=black@0.6`]
    : ['-f', 'lavfi', '-i', `testsrc=${base}:decimals=2`];
}
function writeSubs(kind) {
  const file = path.join(MEDIA, `subs.${kind}`);
  const ts = (t, sep) => {
    const h = String(Math.floor(t / 3600)).padStart(2, '0'); const m = String(Math.floor(t / 60) % 60).padStart(2, '0');
    const sec = t % 60;
    return kind === 'srt' ? `${h}:${m}:${String(sec).padStart(2, '0')}${sep}000` : `${+h}:${m}:${String(sec).padStart(2, '0')}.00`;
  };
  let out = kind === 'srt' ? '' : '[Script Info]\nScriptType: v4.00+\nPlayResX: 1280\nPlayResY: 720\n\n[V4+ Styles]\n'
    + 'Format: Name, Fontname, Fontsize, PrimaryColour, OutlineColour, BackColour, Bold, Italic, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV\n'
    + 'Style: Default,Arial,44,&H0000FFFF,&H00000000,&H64000000,-1,0,1,3,1,2,40,40,40\n\n[Events]\nFormat: Layer, Start, End, Style, Text\n';
  for (let i = 0, t = 1; t < 60; i++, t += 3) {
    out += kind === 'srt'
      ? `${i + 1}\n${ts(t, ',')} --> ${ts(t + 2, ',')}\nSubtitle line ${i + 1} at ${t} s\n\n`
      : `Dialogue: 0,${ts(t)},${ts(t + 2)},Default,{\\i1}Styled line ${i + 1}{\\i0} at ${t} s\n`;
  }
  fs.writeFileSync(file, out);
  return file;
}
function generateSource(s, clock) {
  const out = srcPath(s);
  const args = [...videoInput(s, clock)];
  for (const a of s.audio) args.push('-f', 'lavfi', '-i', `sine=f=${a.f}:sample_rate=${a.rate}:duration=${s.dur}`);
  let subIdx = null;
  if (s.sub) { subIdx = 1 + s.audio.length; args.push('-i', writeSubs(s.sub)); }
  args.push('-map', '0:v');
  s.audio.forEach((_, i) => args.push('-map', `${i + 1}:a`));
  if (subIdx != null) args.push('-map', `${subIdx}:s`, '-c:s', s.sub);
  const vf = [];
  if (s.sar) vf.push(`setsar=${s.sar}`);
  if (s.hdr) {
    vf.push('format=yuv420p10le', 'setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc');
    args.push('-vf', vf.join(','), '-c:v', 'libx265', '-preset', 'ultrafast', '-tag:v', 'hvc1',
      '-x265-params', 'log-level=error:hdr10=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400',
      '-color_primaries', 'bt2020', '-color_trc', 'smpte2084', '-colorspace', 'bt2020nc');
  } else {
    vf.push('format=yuv420p');
    args.push('-vf', vf.join(','), '-c:v', 'libx264', '-preset', 'veryfast', '-crf', '20', '-g', '48');
  }
  s.audio.forEach((a, i) => {
    args.push(`-filter:a:${i}`, `volume=${a.vol}dB,aformat=channel_layouts=${a.ch === '5.1' ? '5.1' : 'stereo'}`, `-c:a:${i}`, 'aac', `-b:a:${i}`, a.ch === '5.1' ? '384k' : '160k');
    if (a.lang) args.push(`-metadata:s:a:${i}`, `language=${a.lang}`);
  });
  args.push('-threads', String(THREADS_ALONE), out);
  runFf(args, s.key);
}
async function cmdMedia() {
  fs.mkdirSync(MEDIA, { recursive: true });
  const log = [];
  let clock = FF.drawtext;
  for (const s of SOURCES.filter((x) => !x.real)) {
    if (s.hdr && !FF.x265) { log.push({ source: s.key, result: 'not generated: FFmpeg has no libx265' }); continue; }
    try { generateSource(s, clock); } catch (e) {
      if (!clock) throw e;
      clock = false;
      generateSource(s, clock);
    }
    log.push({ source: s.key, result: `generated (${clock ? 'testsrc2 + drawtext clock' : 'testsrc with timestamp counter, no drawtext'})` });
  }
  fs.mkdirSync(path.join(SPIKE_DIR, 'tmp'), { recursive: true });
  // Logo: PNG with alpha, generated with lavfi only (drawbox needs no font).
  runFf(['-f', 'lavfi', '-i', 'color=c=black@0.0:s=240x96,format=rgba,drawbox=x=8:y=8:w=224:h=80:color=red@0.6:t=fill,drawbox=x=24:y=24:w=192:h=48:color=white@0.8:t=fill', '-frames:v', '1', path.join(MEDIA, 'logo.png')], 'logo');
  const real = srcByKey.real;
  try {
    const res = await fetch(REAL_URL);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const buf = Buffer.from(await res.arrayBuffer());
    const sha = crypto.createHash('sha256').update(buf).digest('hex');
    if (sha !== REAL_SHA256) throw new Error(`SHA-256 mismatch ${sha}`);
    fs.writeFileSync(srcPath(real), buf);
    log.push({ source: 'real', result: `downloaded, SHA-256 ok (${buf.length} bytes)` });
  } catch (e) {
    log.push({ source: 'real', result: `not measured: download or check failed (${e.message})` });
  }
  table(log);
  saveResult('media', { log, sources: SOURCES.map((s) => ({ key: s.key, label: s.label, available: srcAvailable(s), probe: srcAvailable(s) ? probeSource(srcPath(s)) : null })) });
}
const probeCache = new Map();
function probeSource(file) {
  if (probeCache.has(file)) return probeCache.get(file);
  const r = spawnSync(FFPROBE, ['-v', 'error', '-show_entries', 'format=duration:stream=index,codec_type,codec_name,width,height,r_frame_rate,sample_rate,channels,sample_aspect_ratio,pix_fmt,color_transfer:stream_tags=language', '-of', 'json', file], { encoding: 'utf8' });
  const j = JSON.parse(r.stdout);
  const info = { duration: +j.format.duration, streams: j.streams.map((s) => ({ type: s.codec_type, codec: s.codec_name, w: s.width, h: s.height, fps: s.r_frame_rate, sar: s.sample_aspect_ratio, pix: s.pix_fmt, trc: s.color_transfer, rate: s.sample_rate, ch: s.channels, lang: s.tags?.language })) };
  info.audioCount = info.streams.filter((s) => s.type === 'audio').length;
  info.sar = info.streams.find((s) => s.type === 'video')?.sar;
  info.hdr = info.streams.find((s) => s.type === 'video')?.trc === 'smpte2084';
  probeCache.set(file, info);
  return info;
}

// ---------------------------------------------------------------- the FFmpeg command of a program run
// opts: logo, textBurn, imageBurn, audioIndex, loudnorm, ebur128, size ("WxH" override), noTonemap
function ffmpegArgs({ file, inS, durS, dir, startNumber, tsOffset, burstS, opts = {}, threads }) {
  const info = probeSource(file);
  const pace = (burstS == null) ? [] : ['-readrate', '1', '-readrate_initial_burst', String(burstS)];
  const args = ['-hide_banner', '-nostdin', '-y', '-loglevel', 'error'];
  args.push(...pace, '-ss', String(inS), '-t', String(durS), '-i', file);
  let n = 1;
  let audioIn;
  if (info.audioCount === 0) { args.push(...pace, '-f', 'lavfi', '-t', String(durS), '-i', 'anullsrc=r=48000:cl=stereo'); audioIn = `[${n}:a]`; n++; }
  else audioIn = `[0:a:${opts.audioIndex ?? 0}]`;
  let logoIn = null;
  if (opts.logo) { args.push(...pace, '-loop', '1', '-framerate', String(OUT_FPS), '-t', String(durS), '-i', path.join(MEDIA, 'logo.png')); logoIn = `[${n}:v]`; n++; }
  let imgIn = null;
  if (opts.imageBurn) {
    args.push(...pace, '-f', 'lavfi', '-t', String(durS), '-i', `color=c=black@0.0:s=${OUT_W}x${OUT_H}:r=${OUT_FPS},format=rgba,drawbox=x=360:y=880:w=1200:h=120:color=white@0.9:t=fill:enable='lt(mod(t,4),2)'`);
    imgIn = `[${n}:v]`; n++;
  }
  const [w, h] = (opts.size ?? `${OUT_W}x${OUT_H}`).split('x').map(Number);
  const v = [];
  if (info.sar && info.sar !== '1:1' && info.sar !== '0:1') v.push("scale='trunc(iw*sar/2)*2':ih", 'setsar=1');
  v.push(`scale=${w}:${h}:force_original_aspect_ratio=decrease`, `pad=${w}:${h}:-1:-1`, 'setsar=1');
  if (info.hdr && !opts.noTonemap) {
    const tm = tonemapFilter();
    if (!tm) throw new Error('no tone mapping filter (tonemapx or zscale) in this FFmpeg');
    v.push(tm);
  }
  if (opts.textBurn) {
    if (!FF.subtitles) throw new Error('no subtitles filter (libass) in this FFmpeg');
    const esc = file.replace(/\\/g, '\\\\\\\\').replace(/'/g, "\\\\\\'").replace(/:/g, '\\\\:');
    v.push(`setpts=PTS+${inS}/TB`, `subtitles=filename=${esc}:si=0`, `setpts=PTS-${inS}/TB`);
  }
  // Pinned color tags: a source with its own tags otherwise adds a colr box and the init is no longer shared.
  v.push(`fps=${OUT_FPS}`, 'format=yuv420p', 'setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv');
  let graph = `[0:v]${v.join(',')}[vb]`;
  let vOut = '[vb]';
  if (imgIn) { graph += `;${vOut}${imgIn}overlay=0:0:shortest=1[vi]`; vOut = '[vi]'; }
  if (logoIn) { graph += `;${vOut}${logoIn}overlay=W-w-48:48:shortest=1[vl]`; vOut = '[vl]'; }
  const a = ['aresample=48000', 'aformat=sample_fmts=fltp:channel_layouts=stereo'];
  if (opts.loudnorm) a.push('loudnorm=I=-23:TP=-2:LRA=11', 'aresample=48000');
  if (opts.ebur128) a.push('ebur128=framelog=quiet');
  if (opts.audioShift) a.push('asetpts=PTS+1024', `atrim=end=${durS}`);
  graph += `;${audioIn}${a.join(',')}[ao]`;
  args.push('-filter_complex', graph, '-map', vOut, '-map', '[ao]');
  args.push('-c:v', 'libx264', '-preset', 'veryfast', '-profile:v', 'high', '-b:v', '5M', '-maxrate', '5M', '-bufsize', '10M',
    '-g', String(SEG * OUT_FPS), '-keyint_min', String(SEG * OUT_FPS), '-sc_threshold', '0', '-force_key_frames', `expr:gte(t,n_forced*${SEG})`,
    '-threads', String(threads), '-filter_threads', String(threads),
    '-color_primaries', 'bt709', '-color_trc', 'bt709', '-colorspace', 'bt709', '-color_range', 'tv',
    '-c:a', 'aac', '-b:a', '160k', '-ar', '48000', '-ac', '2',
    '-fflags', '+bitexact', '-flags:v', '+bitexact', '-flags:a', '+bitexact', '-map_metadata', '-1', '-map_chapters', '-1',
    // Output -t: without it the fps filter emits one frame at the out-point, a 1-frame segment (forced keyframe).
    '-t', String(durS), '-output_ts_offset', String(tsOffset),
    '-f', 'hls', '-hls_time', String(SEG), '-hls_list_size', '0', '-hls_segment_type', 'fmp4',
    '-hls_fmp4_init_filename', 'init.mp4', '-start_number', String(startNumber),
    '-hls_segment_filename', path.join(dir, 'seg_%d.m4s'),
    '-hls_segment_options', 'movflags=+frag_discont+skip_sidx:use_editlist=0:avoid_negative_ts=disabled',
    '-hls_flags', 'independent_segments+temp_file', path.join(dir, 'prog.m3u8'));
  return args;
}
function parseProgPlaylist(text) {
  const segs = [];
  const lines = text.split('\n');
  for (let i = 0; i < lines.length; i++) {
    const m = /^#EXTINF:([\d.]+)/.exec(lines[i]);
    if (m) { const f = /seg_(\d+)\.m4s/.exec(lines[i + 1] ?? ''); if (f) segs.push({ j: +f[1], dur: +m[1] }); }
  }
  return segs;
}
function probePackets(buffer, tmpFile) {
  fs.writeFileSync(tmpFile, buffer);
  const r = spawnSync(FFPROBE, ['-v', 'error', '-show_entries', 'packet=stream_index,pts_time,duration_time,flags', '-of', 'json', tmpFile], { encoding: 'utf8' });
  fs.rmSync(tmpFile, { force: true });
  try { return JSON.parse(r.stdout).packets ?? []; } catch { return []; }
}
function spanOf(packets) {
  const out = {};
  for (const p of packets) {
    const k = p.stream_index === 0 ? 'v' : 'a';
    const s = +p.pts_time; const e = s + (+p.duration_time || 0);
    out[k] ??= { start: s, end: e };
    out[k].start = Math.min(out[k].start, s); out[k].end = Math.max(out[k].end, e);
  }
  return out;
}

// ---------------------------------------------------------------- schedule and channel
const SCHEDULE = [
  { src: 'v2398', in: 5, out: 45 },
  { src: 'v25', in: 0, out: 30 },
  { src: 'v2997', in: 10, out: 40 },
  { src: 'vana', in: 0, out: 30 },
  { src: 'real', in: 10, out: 40 },
  { src: 'vhdr', in: 0, out: 30 },
  { src: 'vlang', in: 0, out: 25, opts: { audioIndex: 1 }, note: 'mid-roll part 1, second audio language' },
  { src: 'filler', in: 0, out: 10, note: 'mid-roll filler' },
  { src: 'vlang', in: 25, out: 50, opts: { audioIndex: 1 }, note: 'mid-roll part 2' },
  { src: 'vsrt', in: 0, out: 30, opts: { textBurn: true } },
  { src: 'vass', in: 0, out: 30, opts: { textBurn: true } },
];
function resolveSchedule() {
  const notes = [];
  const progs = SCHEDULE.map((p, k) => {
    let s = srcByKey[p.src];
    const opts = { ...(p.opts ?? {}) };
    if (!srcAvailable(s)) { notes.push(`program ${k}: ${p.src} missing, replaced by v25`); s = srcByKey.v25; }
    if (opts.textBurn && !FF.subtitles) { delete opts.textBurn; notes.push(`program ${k}: no libass, text subtitle not burned in`); }
    if (s.hdr && !tonemapFilter()) { opts.noTonemap = true; notes.push(`program ${k}: no tonemapx/zscale, HDR source converted without tone mapping`); }
    return { k, key: s.key, file: srcPath(s), in: p.in, dur: p.out - p.in, opts, note: p.note };
  });
  return { progs, notes };
}

class Channel {
  constructor({ name, variant, epochMs, aheadS = AHEAD, leadS = LEAD, idleS = IDLE, threads = THREADS_PAIR, mismatchK = 3, probe = false }) {
    // Variants A, B, Amismatch; the suffix "shift" moves the AAC priming samples to the program start.
    this.shift = variant.endsWith('shift');
    variant = variant.replace(/shift$/, '');
    Object.assign(this, { name, variant, epochMs, aheadMs: aheadS * 1000, leadMs: leadS * 1000, idleMs: idleS * 1000, threads, mismatchK, probe });
    const { progs, notes } = resolveSchedule();
    this.progs = progs; this.notes = notes;
    this.N = progs.length;
    this.cum = [0]; for (const p of progs) this.cum.push(this.cum.at(-1) + p.dur);
    this.periodMs = this.cum[this.N] * 1000;
    this.segCount = progs.map((p) => Math.ceil(p.dur / SEG - 1e-9));
    this.cumSegs = [0]; for (const c of this.segCount) this.cumSegs.push(this.cumSegs.at(-1) + c);
    this.root = path.join(SPIKE_DIR, 'live', `${name}-${process.pid}`);
    fs.rmSync(this.root, { recursive: true, force: true });
    fs.mkdirSync(this.root, { recursive: true });
    this.instances = new Map();
    this.done = [];
    this.active = false; this.lastReq = 0;
    this.canonInit = null; this.initHashes = [];
    this.reqs = new Map();
    this.events = [];
    this.disk = { resident: 0, maxResident: 0, written: 0, deleted: 0 };
    this.files = new Map();
    this.runSeq = 0;
    this.timer = setInterval(() => this.tick(), 50);
  }
  close() { clearInterval(this.timer); this.deactivate('close'); fs.rmSync(this.root, { recursive: true, force: true }); }
  progStart(g) { const loop = Math.floor(g / this.N); return this.epochMs + loop * this.periodMs + this.cum[g % this.N] * 1000; }
  seqBase(g) { const loop = Math.floor(g / this.N); return loop * this.cumSegs[this.N] + this.cumSegs[g % this.N]; }
  at(ms) {
    const rel = ms - this.epochMs;
    const loop = Math.floor(rel / this.periodMs);
    let w = rel - loop * this.periodMs; let k = 0;
    while (w >= this.progs[k].dur * 1000) { w -= this.progs[k].dur * 1000; k++; }
    return { g: loop * this.N + k, k, offS: w / 1000 };
  }
  boundaryMs(g) { return this.progStart(g); }
  segEndS(g, j) { return Math.min((j + 1) * SEG, this.progs[g % this.N].dur); }
  touch() {
    this.lastReq = Date.now();
    if (!this.active) { this.active = true; this.events.push({ t: this.lastReq, e: 'activate' }); this.tick(); }
  }
  spawnRun(g, j0, burstS, why) {
    const p = this.progs[g % this.N];
    const dir = path.join(this.root, `run-${g}-${++this.runSeq}`);
    fs.mkdirSync(dir, { recursive: true });
    const S = this.progStart(g);
    const tsOffset = this.variant === 'B' ? 1 + j0 * SEG : 1 + (S - this.epochMs) / 1000 + j0 * SEG;
    const opts = { ...p.opts };
    if (this.variant === 'Amismatch' && p.k === this.mismatchK) opts.size = '1280x720';
    if (this.shift) opts.audioShift = true;
    const args = ffmpegArgs({ file: p.file, inS: p.in + j0 * SEG, durS: p.dur - j0 * SEG, dir, startNumber: j0, tsOffset, burstS, opts, threads: this.threads });
    const proc = spawn(FFMPEG, args, { stdio: ['ignore', 'ignore', 'pipe'] });
    const inst = { g, k: p.k, key: p.key, j0, S, dir, proc, why, burstS, spawnMs: Date.now(), segs: new Map(), exited: false, exitCode: null, stderr: '' };
    proc.stderr.on('data', (d) => { inst.stderr = (inst.stderr + d).slice(-2000); });
    proc.on('exit', (code) => { inst.exited = true; inst.exitCode = code; inst.exitMs = Date.now(); });
    this.instances.set(g, inst);
    this.events.push({ t: inst.spawnMs, e: 'spawn', g, k: p.k, j0, why, burstS });
  }
  pollRun(inst) {
    const text = readFile(path.join(inst.dir, 'prog.m3u8'));
    if (!text) return;
    for (const { j, dur } of parseProgPlaylist(text)) {
      if (inst.segs.has(j)) continue;
      const file = path.join(inst.dir, `seg_${j}.m4s`);
      if (!fs.existsSync(file)) continue;
      const now = Date.now();
      const size = fs.statSync(file).size;
      const due = inst.S + this.segEndS(inst.g, j) * 1000 - this.aheadMs;
      const seq = this.seqBase(inst.g) + j;
      inst.segs.set(j, { j, dur, file, size, seq, readyMs: now, dueMs: due });
      this.files.set(seq, { file, size, g: inst.g });
      this.disk.written += size; this.disk.resident += size;
      if (j === inst.j0) this.onFirstSegment(inst);
      if (this.probe && (j === inst.j0 || j === this.segCount[inst.g % this.N] - 1)) {
        const pk = probePackets(Buffer.concat([fs.readFileSync(path.join(inst.dir, 'init.mp4')), fs.readFileSync(file)]), path.join(this.root, `probe-${inst.g}-${j}.mp4`));
        inst[j === inst.j0 ? 'firstSpan' : 'lastSpan'] = spanOf(pk);
      }
    }
    this.disk.maxResident = Math.max(this.disk.maxResident, this.disk.resident);
  }
  onFirstSegment(inst) {
    const initFile = path.join(inst.dir, 'init.mp4');
    const buf = fs.readFileSync(initFile);
    inst.initHash = crypto.createHash('sha256').update(buf).digest('hex').slice(0, 16);
    inst.initSize = buf.length;
    this.disk.written += buf.length; this.disk.resident += buf.length;
    if (!this.canonInit) { this.canonInit = path.join(this.root, 'init.mp4'); fs.writeFileSync(this.canonInit, buf); this.canonHash = inst.initHash; this.canonBuf = buf; }
    let diff = null;
    if (inst.initHash !== this.canonHash) {
      diff = [];
      for (let i = 0; i < Math.max(buf.length, this.canonBuf.length) && diff.length < 8; i++) if (buf[i] !== this.canonBuf[i]) diff.push(i);
    }
    this.initHashes.push({ g: inst.g, k: inst.k, hash: inst.initHash, size: buf.length, identical: inst.initHash === this.canonHash, firstDiffBytes: diff });
  }
  tick() {
    if (!this.active) return;
    const now = Date.now();
    if (now - this.lastReq > this.idleMs) { this.deactivate('idle'); return; }
    const te = now + this.aheadMs;
    const cur = this.at(te);
    if (!this.instances.size) {
      // Cold start: cover the viewer's start point (hls.js default: 3 segments behind the edge) up to the edge,
      // across a program boundary if needed, so the window holds 3 segments before the player's position.
      const vs = this.at(Math.max(this.epochMs, te - 3 * SEG * 1000));
      for (let g = vs.g; g <= cur.g; g++) {
        const j0 = g === vs.g ? Math.floor(vs.offS / SEG + 1e-9) : 0;
        const S = this.progStart(g);
        const endMs = Math.min(te, S + this.progs[g % this.N].dur * 1000);
        this.spawnRun(g, j0, r3((endMs - S) / 1000 - j0 * SEG + SEG), 'cold');
      }
    }
    if (!this.instances.has(cur.g)) {
      const back = Math.max(0, cur.offS - 3 * SEG);
      const j0 = Math.floor(back / SEG);
      this.spawnRun(cur.g, j0, r3(cur.offS - j0 * SEG + SEG), 'catchup');
    }
    const next = cur.g + 1;
    if (!this.instances.has(next) && now >= this.progStart(next) - this.aheadMs - this.leadMs) this.spawnRun(next, 0, SEG, 'next');
    for (const inst of this.instances.values()) this.pollRun(inst);
    this.prune(now);
  }
  published(now) {
    const out = [];
    const gs = [...this.instances.keys()].sort((a, b) => a - b);
    let prevSeq = null;
    for (const g of gs) {
      const inst = this.instances.get(g);
      for (let j = inst.j0; j < this.segCount[g % this.N]; j++) {
        const s = inst.segs.get(j);
        const due = inst.S + this.segEndS(g, j) * 1000 - this.aheadMs;
        if (due > now) return out;
        if (!s) { inst.lateSeen ??= {}; inst.lateSeen[j] = now - due; return out; }
        if (prevSeq != null && s.seq !== prevSeq + 1) out.length = 0;
        out.push({ ...s, g, pdtMs: inst.S + j * SEG * 1000 });
        prevSeq = s.seq;
      }
    }
    return out;
  }
  dueCount(now) {
    let n = 0;
    for (const [g, inst] of this.instances) for (let j = inst.j0; j < this.segCount[g % this.N]; j++) if (inst.S + this.segEndS(g, j) * 1000 - this.aheadMs <= now) n++;
    return n;
  }
  playlist() {
    const win = this.published(Date.now()).slice(-WINDOW);
    if (!win.length) return null;
    const L = ['#EXTM3U', '#EXT-X-VERSION:7', `#EXT-X-TARGETDURATION:${SEG}`, `#EXT-X-MEDIA-SEQUENCE:${win[0].seq}`];
    if (this.variant === 'B') L.push(`#EXT-X-DISCONTINUITY-SEQUENCE:${win[0].g}`);
    L.push('#EXT-X-INDEPENDENT-SEGMENTS');
    if (this.variant !== 'B') L.push('#EXT-X-MAP:URI="init.mp4"');
    win.forEach((s, i) => {
      if (this.variant === 'B') {
        if (i > 0 && s.g !== win[i - 1].g) L.push('#EXT-X-DISCONTINUITY');
        if (i === 0 || s.g !== win[i - 1].g) L.push(`#EXT-X-MAP:URI="init/${s.g}.mp4"`);
      }
      L.push(`#EXT-X-PROGRAM-DATE-TIME:${new Date(s.pdtMs).toISOString()}`, `#EXTINF:${s.dur.toFixed(6)},`, `seg/${s.seq}.m4s`);
    });
    this.lastWindow = { first: win[0].seq, last: win.at(-1).seq, disc: this.variant === 'B' ? win[0].g : null, t: Date.now() };
    return L.join('\n') + '\n';
  }
  prune(now) {
    const pub = this.published(now);
    if (!pub.length) return;
    const minKeep = pub.at(-1).seq - WINDOW - KEEP + 1;
    for (const [seq, f] of this.files) {
      if (seq >= minKeep) continue;
      fs.rmSync(f.file, { force: true });
      this.disk.resident -= f.size; this.disk.deleted += f.size;
      this.files.delete(seq);
    }
    for (const [g, inst] of this.instances) {
      const lastJ = this.segCount[g % this.N] - 1;
      const last = inst.segs.get(lastJ);
      if (inst.exited && last && last.seq < minKeep) {
        this.retire(inst);
        this.instances.delete(g);
      }
    }
  }
  retire(inst) {
    const segs = [...inst.segs.values()];
    const first = inst.segs.get(inst.j0);
    this.done.push({
      g: inst.g, k: inst.k, key: inst.key, why: inst.why, j0: inst.j0, burstS: inst.burstS, exitCode: inst.exitCode,
      spawnToFirstMs: first ? first.readyMs - inst.spawnMs : null,
      firstSlackMs: first && inst.why === 'next' ? first.dueMs - first.readyMs : null,
      minSlackMs: segs.length && inst.why === 'next' ? Math.min(...segs.map((s) => s.dueMs - s.readyMs)) : null,
      dueBeforeSpawnMs: first ? first.dueMs - inst.spawnMs : null,
      lateSeenMs: inst.lateSeen ? Math.max(...Object.values(inst.lateSeen)) : 0,
      segments: segs.length, firstSpan: inst.firstSpan, lastSpan: inst.lastSpan, S: inst.S, stderr: inst.exitCode ? inst.stderr.trim().split('\n').slice(-2).join(' ') : undefined,
    });
    if (inst.initSize) { this.disk.resident -= inst.initSize; this.disk.deleted += inst.initSize; }
    fs.rmSync(inst.dir, { recursive: true, force: true });
  }
  deactivate(reason) {
    if (!this.active && !this.instances.size) return;
    this.active = false;
    for (const inst of this.instances.values()) {
      if (!inst.exited) { inst.proc.kill('SIGTERM'); setTimeout(() => { if (!inst.exited) inst.proc.kill('SIGKILL'); }, 2000); }
      this.retire(inst);
    }
    this.instances.clear();
    for (const f of this.files.values()) { this.disk.resident -= f.size; this.disk.deleted += f.size; fs.rmSync(f.file, { force: true }); }
    this.files.clear();
    this.events.push({ t: Date.now(), e: 'deactivate', reason });
  }
  stats() {
    return {
      variant: this.variant, aheadS: this.aheadMs / 1000, leadS: this.leadMs / 1000, notes: this.notes,
      runs: [...this.done, ...[...this.instances.values()].map((i) => ({ g: i.g, k: i.k, key: i.key, why: i.why, running: true, spawnToFirstMs: i.segs.get(i.j0) ? i.segs.get(i.j0).readyMs - i.spawnMs : null, firstSlackMs: i.segs.get(i.j0) && i.why === 'next' ? i.segs.get(i.j0).dueMs - i.segs.get(i.j0).readyMs : null, firstSpan: i.firstSpan, lastSpan: i.lastSpan, S: i.S }))],
      initHashes: this.initHashes, disk: { ...this.disk }, events: this.events,
    };
  }
}

// ---------------------------------------------------------------- HTTP server
const PAGE = `<!doctype html><meta charset="utf-8"><title>m6 live</title>
<style>body{font:14px monospace;background:#111;color:#eee}video{width:640px;background:#000}</style>
<video muted playsinline></video><pre id="out"></pre><script src="/hls.js"></script><script>
const q = new URLSearchParams(location.search);
const ch = q.get('ch'); const engine = q.get('engine') || 'hlsjs';
const cfg = JSON.parse(q.get('cfg') || '{}'); const pdtSeek = q.get('pdt') === '1';
const m = window.__m = { ev: [], samples: [], sbs: [], t0: performance.timeOrigin, engine };
const v = document.querySelector('video');
let hls = null;
const pdt = () => {
  if (hls) return hls.playingDate ? hls.playingDate.getTime() : null;
  const d = v.getStartDate ? v.getStartDate() : null;
  return d && !isNaN(d.getTime()) ? d.getTime() + v.currentTime * 1000 : null;
};
if (window.MediaSource) {
  const add = MediaSource.prototype.addSourceBuffer;
  MediaSource.prototype.addSourceBuffer = function (mime) { const sb = add.call(this, mime); m.sbs.push({ mime, sb }); return sb; };
}
for (const e of ['waiting', 'playing', 'pause', 'play', 'seeking', 'seeked', 'stalled', 'ended', 'error'])
  v.addEventListener(e, () => m.ev.push({ e, t: Date.now(), ct: v.currentTime, pdt: pdt() }));
if (v.requestVideoFrameCallback) v.requestVideoFrameCallback(() => m.ev.push({ e: 'firstframe', t: Date.now(), pdt: pdt() }));
let corrected = false;
v.addEventListener('playing', () => {
  if (!pdtSeek || corrected) return;
  corrected = true;
  setTimeout(() => { const p = pdt(); if (p == null) return; const off = p - Date.now(); m.ev.push({ e: 'pdtcorrect', t: Date.now(), off });
    if (Math.abs(off) > 300) v.currentTime = v.currentTime - off / 1000; }, 300);
});
const src = '/ch/' + ch + '/live.m3u8';
if (engine === 'native' || !(window.Hls && Hls.isSupported())) { m.engine = 'native'; v.src = src; }
else {
  hls = window.__hls = new Hls(cfg);
  hls.on(Hls.Events.ERROR, (_, d) => m.ev.push({ e: 'hlserror', t: Date.now(), details: d.details, fatal: d.fatal, sn: d.frag ? d.frag.sn : null, msg: d.error ? String(d.error.message || d.error).slice(0, 160) : (d.reason || null), ct: v.currentTime }));
  hls.on(Hls.Events.FRAG_BUFFERED, (_, d) => m.ev.push({ e: 'fragbuffered', t: Date.now(), sn: d.frag.sn, cc: d.frag.cc, start: +d.frag.start.toFixed(3), dur: +d.frag.duration.toFixed(3) }));
  hls.loadSource(src); hls.attachMedia(v);
}
v.play().catch(() => {});
const rng = (b) => { const r = []; for (let i = 0; i < b.length; i++) r.push([+b.start(i).toFixed(3), +b.end(i).toFixed(3)]); return r; };
window.__final = () => ({ ...m, sbs: m.sbs.map((s) => { try { return { mime: s.mime, buffered: rng(s.sb.buffered) }; } catch { return { mime: s.mime, buffered: 'removed' }; } }),
  buffered: rng(v.buffered), quality: v.getVideoPlaybackQuality ? (({ totalVideoFrames, droppedVideoFrames }) => ({ totalVideoFrames, droppedVideoFrames }))(v.getVideoPlaybackQuality()) : null });
let waits = 0, waitMs = 0, waitStart = null, first = null;
v.addEventListener('waiting', () => { waits++; waitStart = Date.now(); });
v.addEventListener('playing', () => { if (first == null) first = Date.now() - performance.timeOrigin; if (waitStart) { waitMs += Date.now() - waitStart; waitStart = null; } });
setInterval(() => {
  const p = pdt();
  m.samples.push({ t: Date.now(), ct: v.currentTime, pdt: p, paused: v.paused, rs: v.readyState });
  if (m.samples.length > 4000) m.samples.splice(0, 1000);
  document.getElementById('out').textContent = 'engine ' + m.engine + ' channel ' + ch + '\\nfirst playing after page load: ' + (first == null ? '-' : Math.round(first) + ' ms')
    + '\\nshown minus scheduled (PDT of the shown frame minus wall clock): ' + (p == null ? '-' : ((p - Date.now()) / 1000).toFixed(2) + ' s')
    + '\\nwaiting events: ' + waits + ', waiting total: ' + (waitMs / 1000).toFixed(2) + ' s' + (waitStart ? ' (waiting now)' : '')
    + '\\ncurrentTime ' + v.currentTime.toFixed(2) + ' paused ' + v.paused + ' readyState ' + v.readyState;
}, 250);
</script>`;

function startServer(channels, { port = 0, host = '127.0.0.1' } = {}) {
  const hlsJs = fs.readFileSync(HLSJS);
  const server = http.createServer(async (req, res) => {
    const url = new URL(req.url, 'http://x');
    if (url.pathname === '/hls.js') { res.writeHead(200, { 'Content-Type': 'text/javascript' }); return res.end(hlsJs); }
    if (url.pathname === '/page' || url.pathname === '/safari') {
      let page = PAGE;
      if (url.pathname === '/safari' && !url.searchParams.get('engine')) page = page.replace("q.get('engine') || 'hlsjs'", "'native'");
      res.writeHead(200, { 'Content-Type': 'text/html' }); return res.end(page);
    }
    const m = /^\/ch\/([^/]+)\/(.+)$/.exec(url.pathname);
    const ch = m && channels.get(m[1]);
    if (!ch) { res.writeHead(404); return res.end(); }
    const name = m[2];
    ch.touch();
    if (name === 'live.m3u8') {
      const t0 = Date.now();
      let text = null;
      while (Date.now() - t0 < 20000) {
        const pub = ch.published(Date.now());
        if (pub.length && pub.length >= Math.min(3, ch.dueCount(Date.now()))) { text = ch.playlist(); break; }
        await sleep(50);
      }
      text ??= ch.playlist();
      if (!text) { res.writeHead(503, { 'Retry-After': '1' }); return res.end(); }
      ch.reqs.set('playlist', (ch.reqs.get('playlist') ?? 0) + 1);
      res.writeHead(200, { 'Content-Type': 'application/vnd.apple.mpegurl', 'Cache-Control': 'no-store' });
      return res.end(text);
    }
    let file = null;
    if (name === 'init.mp4' && ch.canonInit) file = ch.canonInit;
    let mm;
    if ((mm = /^init\/(\d+)\.mp4$/.exec(name))) { const inst = ch.instances.get(+mm[1]); if (inst?.initHash) file = path.join(inst.dir, 'init.mp4'); }
    if ((mm = /^seg\/(\d+)\.m4s$/.exec(name))) {
      const f = ch.files.get(+mm[1]);
      if (f) { file = f.file; ch.reqs.set(+mm[1], (ch.reqs.get(+mm[1]) ?? 0) + 1); }
    }
    if (!file || !fs.existsSync(file)) { res.writeHead(404); return res.end(); }
    const body = fs.readFileSync(file);
    res.writeHead(200, { 'Content-Type': 'video/mp4', 'Content-Length': body.length, 'Cache-Control': 'no-store' });
    res.end(body);
  });
  return new Promise((r) => server.listen(port, host, () => r(server)));
}

// ---------------------------------------------------------------- browser helpers
function loadPlaywright() { return require(PW_PATH); }
async function openPage(browser, base, ch, { cfg = {}, pdt = false } = {}) {
  const ctx = await browser.newContext();
  const page = await ctx.newPage();
  const url = `${base}/page?ch=${encodeURIComponent(ch)}&cfg=${encodeURIComponent(JSON.stringify(cfg))}${pdt ? '&pdt=1' : ''}`;
  await page.goto(url);
  return { ctx, page };
}
async function waitFor(page, fn, arg, timeoutMs) {
  const t0 = Date.now();
  while (Date.now() - t0 < timeoutMs) { if (await page.evaluate(fn, arg)) return true; await sleep(200); }
  return false;
}
function stallsFrom(m) {
  // Waiting intervals (waiting -> next playing) and frozen intervals (not paused, currentTime unchanged >= 500 ms).
  const waits = [];
  let open = null;
  const firstPlaying = m.ev.find((e) => e.e === 'playing')?.t ?? Infinity;
  for (const e of m.ev) {
    if (e.e === 'waiting' && !open && e.t >= firstPlaying) open = e;
    if (e.e === 'playing' && open) { waits.push({ t: open.t, pdt: open.pdt, ms: e.t - open.t }); open = null; }
  }
  if (open) waits.push({ t: open.t, pdt: open.pdt, ms: null, open: true });
  const frozen = [];
  let fs0 = null;
  for (let i = 1; i < m.samples.length; i++) {
    const a = m.samples[i - 1], b = m.samples[i];
    if (b.t < firstPlaying || a.paused || b.paused) { if (fs0) { frozen.push(fs0); fs0 = null; } continue; }
    if (b.ct === a.ct) { fs0 ??= { t: a.t, pdt: a.pdt, ms: 0 }; fs0.ms = b.t - fs0.t; }
    else if (fs0) { if (fs0.ms >= 500) frozen.push(fs0); fs0 = null; }
  }
  if (fs0 && fs0.ms >= 500) frozen.push(fs0);
  return { waits, frozen: frozen.filter((f) => f.ms >= 500) };
}
function offsetAt(m, fromMs, toMs) {
  const xs = m.samples.filter((s) => s.t >= fromMs && s.t <= toMs && s.pdt != null && !s.paused).map((s) => s.pdt - s.t);
  return xs.length ? Math.round(median(xs)) : null;
}

// ---------------------------------------------------------------- commands
async function withServer(fn) {
  const channels = new Map();
  const server = await startServer(channels);
  const base = `http://127.0.0.1:${server.address().port}`;
  try { return await fn(channels, base); } finally {
    for (const c of channels.values()) c.close();
    server.close();
  }
}
function requireMedia() {
  if (!fs.existsSync(path.join(MEDIA, 'logo.png'))) { console.error('run the media command first'); process.exit(2); }
}

async function cmdBrowser(browserName, variant, windows = [2, 5]) {
  requireMedia();
  const pw = loadPlaywright();
  const browser = await pw[browserName].launch();
  const version = browser.version();
  const out = [];
  await withServer(async (channels, base) => {
    for (const [wi, from] of windows.entries()) {
      const tmp = new Channel({ name: 'x', variant, epochMs: 0 });
      const cum = tmp.cum; tmp.close();
      // Tune in 15 s before the end of program `from`, so the viewer crosses boundaries from->from+1 .. from+3.
      const now = Date.now();
      const epochMs = now - cum[from + 1] * 1000 + 15000;
      const name = `${variant}-${from}-${now}`;
      const ch = new Channel({ name, variant, epochMs, probe: true });
      channels.set(name, ch);
      const bounds = [1, 2, 3].map((d) => ch.boundaryMs(from + d));
      const v1 = await openPage(browser, base, name);
      const v2 = wi === 0 ? await openPage(browser, base, name) : null;
      const until = bounds[2] + 10000;
      await waitFor(v1.page, (u) => { const s = window.__m.samples.at(-1); return s && s.pdt != null && s.pdt > u; }, until, until - Date.now() + 40000);
      let pause = null;
      if (wi === windows.length - 1) {
        await v1.page.evaluate(() => { window.__m.ev.push({ e: 'pausetest', t: Date.now() }); document.querySelector('video').pause(); });
        await sleep(30000);
        const tPlay = Date.now();
        await v1.page.evaluate(() => { window.__m.ev.push({ e: 'resumetest', t: Date.now() }); document.querySelector('video').play(); });
        await sleep(8000);
        pause = { tPlay };
      }
      const m = await v1.page.evaluate(() => window.__final());
      const m2 = v2 ? await v2.page.evaluate(() => window.__final()) : null;
      await v1.ctx.close(); if (v2) await v2.ctx.close();
      const st = ch.stats();
      ch.close(); channels.delete(name);
      const { waits, frozen } = stallsFrom(m);
      const firstPlaying = m.ev.find((e) => e.e === 'playing');
      const perBoundary = bounds.map((b, i) => {
        const inW = (x) => x.pdt != null && Math.abs(x.pdt - b) <= 10000;
        const w = waits.filter(inW); const f = frozen.filter(inW);
        const reached = m.samples.some((s) => s.pdt != null && s.pdt >= b + 1000);
        return { boundary: `${from + i}->${from + i + 1}`, reached, waiting: w.length, waitingMs: w.reduce((a, x) => a + (x.ms ?? 0), 0), frozen: f.length, frozenMs: f.reduce((a, x) => a + x.ms, 0) };
      });
      let pauseRes = null;
      if (pause) {
        const after = m.ev.filter((e) => e.t >= pause.tPlay);
        const playing = after.find((e) => e.e === 'playing');
        const resumeEv = m.ev.find((e) => e.e === 'resumetest');
        const before = m.samples.filter((s) => s.t < resumeEv.t - 30000 && s.pdt != null).at(-1);
        pauseRes = {
          offsetBeforePauseMs: before ? before.pdt - before.t : null,
          resumeToPlayingMs: playing ? playing.t - pause.tPlay : null,
          offsetAfterResumeMs: offsetAt(m, pause.tPlay + 3000, pause.tPlay + 8000),
          seekedOnResume: after.some((e) => e.e === 'seeking'),
          errorsAfterResume: after.filter((e) => e.e === 'hlserror').map((e) => `${e.details}${e.fatal ? ' (fatal)' : ''}`),
        };
      }
      const seqReq = [...ch.reqs.entries()].filter(([k]) => typeof k === 'number');
      const runsOfWindow = st.runs.filter((r) => r.k >= from && r.k <= from + 3);
      out.push({
        window: wi, from, boundaries: perBoundary,
        firstPlayingAfterLoadMs: firstPlaying ? Math.round(firstPlaying.t - m.t0) : null,
        tuneInOffsetMs: firstPlaying ? offsetAt(m, firstPlaying.t + 2000, firstPlaying.t + 6000) : null,
        endOffsetMs: offsetAt(m, until - 8000, until),
        allWaits: waits.map((x) => ({ ...x, nearestBoundaryS: relBoundary(x.pdt, bounds) })),
        allFrozen: frozen.map((x) => ({ ...x, nearestBoundaryS: relBoundary(x.pdt, bounds) })),
        errors: m.ev.filter((e) => e.e === 'hlserror').map((e) => `${e.details}${e.fatal ? ' (fatal)' : ''}`),
        sourceBuffers: m.sbs, videoBuffered: m.buffered, quality: m.quality,
        viewer2: m2 ? { firstPlayingAfterLoadMs: (() => { const p = m2.ev.find((e) => e.e === 'playing'); return p ? Math.round(p.t - m2.t0) : null; })(), errors: m2.ev.filter((e) => e.e === 'hlserror').length } : null,
        segmentRequests: seqReq.length ? { segments: seqReq.length, requestedTwice: seqReq.filter(([, n]) => n >= 2).length, requestedOnce: seqReq.filter(([, n]) => n === 1).length } : null,
        ffmpegRuns: st.runs.length, runs: runsOfWindow.map((r) => ({ k: r.k, key: r.key, why: r.why, spawnToFirstMs: r.spawnToFirstMs, firstSlackMs: r.firstSlackMs, minSlackMs: r.minSlackMs, lateSeenMs: r.lateSeenMs, exitCode: r.exitCode, av: avOf(r, ch, variant) })),
        initHashes: st.initHashes, disk: st.disk, notes: st.notes, pause: pauseRes,
        trace: m.ev.filter((e) => ['hlserror', 'fragbuffered', 'waiting', 'playing', 'seeking'].includes(e.e)).map((e) => ({ ...e, t: e.t - m.t0, pdt: e.pdt != null ? relBoundary(e.pdt, bounds) : undefined })),
      });
    }
  });
  await browser.close();
  console.log(`\nbrowser ${browserName} ${version}, variant ${variant}`);
  table(out.flatMap((w) => w.boundaries.map((b) => ({ ...b, firstPlayingMs: w.firstPlayingAfterLoadMs, tuneInOffMs: w.tuneInOffsetMs, errors: w.errors.length }))));
  table(out.flatMap((w) => w.runs.map((r) => ({ k: r.k, src: r.key, why: r.why, spawnToFirstMs: r.spawnToFirstMs, firstSlackMs: r.firstSlackMs, lateMs: r.lateSeenMs, vStartErrMs: r.av?.vStartErrMs, aMinusVStartMs: r.av?.aMinusVStartMs, aMinusVEndMs: r.av?.aMinusVEndMs, vEndErrMs: r.av?.vEndErrMs }))));
  for (const w of out) console.log(`window ${w.window}: waits ${JSON.stringify(w.allWaits.map((x) => [x.ms, x.nearestBoundaryS]))}, frozen ${JSON.stringify(w.allFrozen.map((x) => [x.ms, x.nearestBoundaryS]))}, errors ${w.errors.join(' ')}, end offset ${w.endOffsetMs} ms`);
  for (const w of out) console.log(`window ${w.window}: init identical ${w.initHashes.filter((h) => h.identical).length}/${w.initHashes.length}, segments read by 2 viewers ${w.segmentRequests?.requestedTwice ?? '-'}/${w.segmentRequests?.segments ?? '-'}, sourceBuffers ${JSON.stringify(w.sourceBuffers)}${w.pause ? `, pause ${JSON.stringify(w.pause)}` : ''}`);
  saveResult(`browser-${browserName}-${variant}`, { browser: browserName, browserVersion: version, variant, aheadS: AHEAD, leadS: LEAD, windows: out });
}
function relBoundary(pdt, bounds) {
  if (pdt == null) return null;
  const b = bounds.reduce((x, y) => (Math.abs(pdt - y) < Math.abs(pdt - x) ? y : x));
  return r1((pdt - b) / 1000);
}
function avOf(r, ch, variant) {
  // Expected start/end of the program on the output timeline: A = 1 + (S - epoch) [+ j0*SEG], B = 1 [+ j0*SEG].
  if (!r.firstSpan?.v || !r.lastSpan?.v) return null;
  const base = variant.startsWith('B') ? 1 : 1 + (r.S - ch.epochMs) / 1000;
  const dur = ch.progs[r.k].dur;
  const ms = (x) => Math.round(x * 1000);
  return {
    vStartErrMs: ms(r.firstSpan.v.start - (base + r.j0 * SEG)), aStartErrMs: r.firstSpan.a ? ms(r.firstSpan.a.start - (base + r.j0 * SEG)) : null,
    vEndErrMs: ms(r.lastSpan.v.end - (base + dur)), aEndErrMs: r.lastSpan.a ? ms(r.lastSpan.a.end - (base + dur)) : null,
    aMinusVStartMs: r.firstSpan.a ? ms(r.firstSpan.a.start - r.firstSpan.v.start) : null,
    aMinusVEndMs: r.lastSpan.a ? ms(r.lastSpan.a.end - r.lastSpan.v.end) : null,
  };
}

const TUNE_MODES = [
  { mode: 'default', aheadS: 0, cfg: {}, pdt: false, desc: 'edge = wall clock, hls.js defaults (liveSyncDurationCount 3)' },
  { mode: 'sync7', aheadS: 0, cfg: { liveSyncDuration: 7, liveMaxLatencyDuration: 30 }, pdt: false, desc: 'edge = wall clock, liveSyncDuration 7 s' },
  { mode: 'ahead', aheadS: AHEAD, cfg: {}, pdt: false, desc: `server encodes ${AHEAD} s ahead, hls.js defaults` },
  { mode: 'ahead-pdt', aheadS: AHEAD, cfg: {}, pdt: true, desc: `server ${AHEAD} s ahead, one PDT correction seek after first playing` },
];
async function cmdTunein(browserName, variant) {
  requireMedia();
  const pw = loadPlaywright();
  const browser = await pw[browserName].launch();
  const version = browser.version();
  const rows = [];
  await withServer(async (channels, base) => {
    for (const md of TUNE_MODES) {
      for (const [i, phase] of [0, 3, null].entries()) {
        const warm = phase == null;
        const now = Date.now();
        const name = `${variant}-${md.mode}-${i}-${now}`;
        let ch;
        if (warm) {
          // Warm: a first viewer starts the channel, the measured viewer joins 25 s later.
          ch = new Channel({ name, variant, epochMs: now - 44000, aheadS: md.aheadS });
          channels.set(name, ch);
          const first = await openPage(browser, base, name, { cfg: md.cfg });
          await sleep(25000);
          rows.push(await measureTune(browser, base, name, md, 'warm', ch));
          await first.ctx.close();
        } else {
          // Tune in 10 s (+ phase) into program 1, so the cold window can reach back into program 0.
          ch = new Channel({ name, variant, epochMs: now - (50 + phase) * 1000, aheadS: md.aheadS });
          channels.set(name, ch);
          rows.push(await measureTune(browser, base, name, md, `cold+${phase}s`, ch));
        }
        ch.close(); channels.delete(name);
      }
    }
  });
  await browser.close();
  console.log(`\ntune-in ${browserName} ${version}, variant ${variant}`);
  table(rows.map(({ samples, ...r }) => r));
  saveResult(`tunein-${browserName}-${variant}`, { browser: browserName, browserVersion: version, variant, modes: TUNE_MODES, rows });
}
async function measureTune(browser, base, name, md, kind, ch) {
  const tLoad = Date.now();
  const v = await openPage(browser, base, name, { cfg: md.cfg, pdt: md.pdt });
  await waitFor(v.page, () => window.__m.ev.some((e) => e.e === 'playing'), null, 30000);
  await sleep(md.pdt ? 8000 : 6500);
  const m = await v.page.evaluate(() => window.__final());
  await v.ctx.close();
  const playing = m.ev.find((e) => e.e === 'playing');
  const frame = m.ev.find((e) => e.e === 'firstframe');
  const corr = m.ev.find((e) => e.e === 'pdtcorrect');
  const seeked = corr ? m.ev.find((e) => e.e === 'seeked' && e.t >= corr.t) : null;
  const settle = seeked ? seeked.t : playing?.t;
  const { waits } = stallsFrom(m);
  return {
    mode: md.mode, kind, aheadS: md.aheadS,
    firstPlayingMs: playing ? Math.round(playing.t - m.t0) : null,
    firstFrameMs: frame ? Math.round(frame.t - m.t0) : null,
    offsetAtPlayingMs: playing?.pdt != null ? playing.pdt - playing.t : null,
    offsetMs: settle ? offsetAt(m, settle + 1500, settle + 5500) : null,
    correctionMs: corr ? Math.round(corr.off) : null,
    correctedPlayingMs: seeked ? Math.round(seeked.t - m.t0) : null,
    waiting: waits.length, playlistDelayHint: Math.round((playing?.t ?? tLoad) - tLoad),
  };
}

async function cmdLead() {
  requireMedia();
  const { progs } = resolveSchedule();
  const rows = [];
  const dir = path.join(SPIKE_DIR, 'lead');
  for (const p of progs) {
    for (const [kind, burst, wantSegs] of [['next (burst 6 s)', SEG, 2], ['cold (burst 24 s)', 4 * SEG, 4]]) {
      fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true });
      const args = ffmpegArgs({ file: p.file, inS: p.in, durS: p.dur, dir, startNumber: 0, tsOffset: 1, burstS: burst, opts: p.opts, threads: THREADS_PAIR });
      const t0 = Date.now();
      const proc = spawn(FFMPEG, args, { stdio: ['ignore', 'ignore', 'pipe'] });
      let err = '';
      proc.stderr.on('data', (x) => { err += x; });
      const exited = new Promise((r) => proc.once('exit', r));
      const ready = [];
      while (ready.length < wantSegs && Date.now() - t0 < 40000 && proc.exitCode == null) {
        const segs = parseProgPlaylist(readFile(path.join(dir, 'prog.m3u8')) ?? '');
        while (ready.length < segs.length) ready.push(Date.now() - t0);
        await sleep(20);
      }
      proc.kill('SIGKILL');
      await exited;
      rows.push({ k: p.k, src: p.key, kind, seg1Ms: ready[0] ?? null, seg2Ms: ready[1] ?? null, seg3Ms: ready[2] ?? null, seg4Ms: ready[3] ?? null, error: ready.length ? '' : err.trim().split('\n').slice(-1)[0] });
    }
  }
  fs.rmSync(dir, { recursive: true, force: true });
  table(rows);
  saveResult('lead', { threads: THREADS_PAIR, rows });
}

function boxPath(buf, offset) {
  const containers = new Set(['moov', 'trak', 'mdia', 'minf', 'stbl', 'mvex', 'dinf', 'edts', 'udta']);
  const walk = (start, end, prefix) => {
    let p = start;
    while (p + 8 <= end) {
      const size = buf.readUInt32BE(p); const type = buf.toString('latin1', p + 4, p + 8);
      if (size < 8) return prefix;
      if (offset >= p && offset < p + size) {
        const name = `${prefix}/${type}`;
        if (containers.has(type)) return walk(p + 8, p + size, name);
        if (type === 'stsd') return walk(p + 16, p + size, name);
        if (type === 'avc1' || type === 'mp4a') return walk(p + (type === 'avc1' ? 86 : 36), p + size, name);
        return name;
      }
      p += size;
    }
    return prefix;
  };
  return walk(0, buf.length, '');
}
function boxList(buf) {
  const out = [];
  const containers = new Set(['moov', 'trak', 'mdia', 'minf', 'stbl', 'mvex', 'dinf', 'edts', 'udta']);
  const walk = (start, end, prefix) => {
    for (let p = start; p + 8 <= end;) {
      const size = buf.readUInt32BE(p); const type = buf.toString('latin1', p + 4, p + 8);
      if (size < 8) return;
      const name = `${prefix}/${type}`;
      out.push(name);
      if (containers.has(type)) walk(p + 8, p + size, name);
      else if (type === 'stsd') walk(p + 16, p + size, name);
      else if (type === 'avc1') walk(p + 86, p + size, name);
      else if (type === 'mp4a') walk(p + 36, p + size, name);
      p += size;
    }
  };
  walk(0, buf.length, '');
  return out;
}
async function cmdInitcheck() {
  requireMedia();
  const { progs } = resolveSchedule();
  const dir = path.join(SPIKE_DIR, 'initcheck');
  const rows = [];
  let canon = null;
  for (const p of progs) {
    fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true });
    const r = spawnSync(FFMPEG, ffmpegArgs({ file: p.file, inS: p.in, durS: SEG, dir, startNumber: 0, tsOffset: 1, burstS: null, opts: p.opts, threads: THREADS_ALONE }), { encoding: 'utf8' });
    if (r.status !== 0) { rows.push({ k: p.k, src: p.key, identical: 'error', diff: r.stderr.trim().slice(-120) }); continue; }
    const buf = fs.readFileSync(path.join(dir, 'init.mp4'));
    canon ??= buf;
    // Boxes present in one init only, or the deepest differing box when the layout is the same.
    const a = boxList(canon); const b = boxList(buf);
    let diff = [...b.filter((x) => !a.includes(x)).map((x) => `+${x}`), ...a.filter((x) => !b.includes(x)).map((x) => `-${x}`)];
    if (!diff.length && !buf.equals(canon)) {
      for (let i = 0; i < buf.length; i++) if (buf[i] !== canon[i]) { diff = [boxPath(canon, i)]; break; }
    }
    rows.push({ k: p.k, src: p.key, size: buf.length, sha256: crypto.createHash('sha256').update(buf).digest('hex').slice(0, 16), identical: buf.equals(canon), diff: diff.join(' ') });
  }
  fs.rmSync(dir, { recursive: true, force: true });
  table(rows);
  saveResult('initcheck', { rows });
}

function timeWrapped(args) {
  const timeArgs = linux ? ['-v', FFMPEG, ...args] : ['-l', FFMPEG, ...args];
  const t0 = process.hrtime.bigint();
  const r = spawnSync('/usr/bin/time', timeArgs, { encoding: 'utf8', maxBuffer: 64 * 2 ** 20, env: { ...process.env, LC_ALL: 'C' } });
  const wall = Number(process.hrtime.bigint() - t0) / 1e9;
  if (r.error) throw new Error(`/usr/bin/time: ${r.error.message}`);
  let user, sys;
  if (linux) {
    user = +/User time \(seconds\): ([\d.]+)/.exec(r.stderr)?.[1]; sys = +/System time \(seconds\): ([\d.]+)/.exec(r.stderr)?.[1];
  } else {
    const m = /([\d.]+) real\s+([\d.]+) user\s+([\d.]+) sys/.exec(r.stderr); user = +m?.[2]; sys = +m?.[3];
  }
  return { status: r.status, wall, cpu: user + sys, stderr: r.stderr };
}
async function cmdCpu() {
  requireMedia();
  const dir = path.join(SPIKE_DIR, 'cpu');
  const rows = [];
  const cases = [];
  for (const s of SOURCES) {
    if (!srcAvailable(s) || s.key === 'filler') continue;
    const info = probeSource(srcPath(s));
    cases.push({ s, variant: 'base', opts: {} });
    cases.push({ s, variant: 'logo', opts: { logo: true } });
    cases.push({ s, variant: 'loudnorm', opts: { loudnorm: true } });
    cases.push({ s, variant: 'ebur128', opts: { ebur128: true } });
    if (s.hdr) cases.push({ s, variant: 'no tone mapping', opts: { noTonemap: true } });
    if (s.sub) cases.push({ s, variant: `text burn-in (${s.sub}, libass)`, opts: { textBurn: true } });
    if (s.key === 'v25') cases.push({ s, variant: 'image burn-in (overlay proxy)', opts: { imageBurn: true } });
    if (info.audioCount > 1) cases.push({ s, variant: 'audio language 2', opts: { audioIndex: 1 } });
    if (s.key === 'v25') cases.push({ s, variant: 'logo + image burn-in + loudnorm', opts: { logo: true, imageBurn: true, loudnorm: true } });
  }
  for (const c of cases) {
    const info = probeSource(srcPath(c.s));
    const durS = Math.floor(info.duration);
    fs.rmSync(dir, { recursive: true, force: true }); fs.mkdirSync(dir, { recursive: true });
    let row = { source: c.s.key, variant: c.variant, outS: durS };
    try {
      const args = ffmpegArgs({ file: srcPath(c.s), inS: 0, durS, dir, startNumber: 0, tsOffset: 1, burstS: null, opts: c.opts, threads: THREADS_ALONE });
      const t = timeWrapped(args);
      if (t.status !== 0) throw new Error(t.stderr.trim().split('\n').filter((l) => !/^\s/.test(l)).slice(-1)[0] ?? `exit ${t.status}`);
      row = { ...row, cpuS: r1(t.cpu), wallS: r1(t.wall), cpuPerOutS: r3(t.cpu / durS), speed: r1(durS / t.wall) };
    } catch (e) {
      row = { ...row, cpuS: null, wallS: null, cpuPerOutS: null, speed: null, notMeasured: e.message.slice(0, 160) };
    }
    rows.push(row);
    console.log(JSON.stringify(row));
  }
  fs.rmSync(dir, { recursive: true, force: true });
  const loud = [];
  for (const s of SOURCES) {
    if (!srcAvailable(s)) continue;
    const info = probeSource(srcPath(s));
    for (let a = 0; a < Math.max(1, info.audioCount); a++) {
      if (!info.audioCount) { loud.push({ source: s.key, track: '-', integratedLufs: 'no audio', lra: null, truePeak: null }); break; }
      const r = spawnSync(FFMPEG, ['-hide_banner', '-nostdin', '-i', srcPath(s), '-map', `0:a:${a}`, '-af', 'ebur128=peak=true:framelog=quiet', '-f', 'null', '-'], { encoding: 'utf8' });
      const sum = r.stderr.slice(r.stderr.lastIndexOf('Summary:'));
      loud.push({ source: s.key, track: a, integratedLufs: +/I:\s+(-?[\d.]+) LUFS/.exec(sum)?.[1], lra: +/LRA:\s+([\d.]+) LU/.exec(sum)?.[1], truePeak: +/Peak:\s+(-?[\d.]+) dBFS/.exec(sum)?.[1] });
    }
  }
  console.log('\nCPU seconds per output second (unpaced, threads ' + THREADS_ALONE + ')');
  table(rows.map((r) => ({ ...r, notMeasured: r.notMeasured ?? '' })));
  console.log('\nLoudness of the sources (EBU R128)');
  table(loud);
  saveResult('cpu', { threads: THREADS_ALONE, rows, loudness: loud });
}

async function cmdRestart(variant) {
  requireMedia();
  const res = await withServer(async (channels, base) => {
    const name = `restart-${variant}`;
    const now = Date.now();
    const ch = new Channel({ name, variant, epochMs: now - 20000, probe: false });
    channels.set(name, ch);
    const url = `${base}/ch/${name}/live.m3u8`;
    const seen = [];
    async function viewer(id, untilMs) {
      const got = new Set();
      while (Date.now() < untilMs) {
        const r = await fetch(url);
        if (r.ok) {
          const text = await r.text();
          const seq = +/MEDIA-SEQUENCE:(\d+)/.exec(text)[1];
          const disc = /DISCONTINUITY-SEQUENCE:(\d+)/.exec(text)?.[1];
          seen.push({ id, t: Date.now(), seq, disc: disc == null ? null : +disc });
          for (const s of text.match(/seg\/\d+\.m4s/g) ?? []) if (!got.has(s)) { got.add(s); await (await fetch(`${base}/ch/${name}/${s}`)).arrayBuffer(); }
        }
        await sleep(2000);
      }
    }
    const runEnd = Date.now() + 45000;
    await Promise.all([viewer(1, runEnd), viewer(2, runEnd)]);
    const lastReq = Date.now();
    const before = { ...ch.lastWindow };
    const spawnsBefore = ch.events.filter((e) => e.e === 'spawn').length;
    const segReq = [...ch.reqs.entries()].filter(([k]) => typeof k === 'number');
    const diskBefore = { ...ch.disk };
    while (ch.active && Date.now() - lastReq < 90000) await sleep(200);
    const stopAfterMs = Date.now() - lastReq;
    const diskAfterStop = { ...ch.disk };
    await sleep(Math.max(0, lastReq + 80000 - Date.now()));
    const t1 = Date.now();
    const r = await fetch(url);
    const text = await r.text();
    const coldFirstPlaylistMs = Date.now() - t1;
    const after = { seq: +/MEDIA-SEQUENCE:(\d+)/.exec(text)[1], disc: +(/DISCONTINUITY-SEQUENCE:(\d+)/.exec(text)?.[1] ?? NaN) };
    const pdt0 = Date.parse(/PROGRAM-DATE-TIME:(\S+)/.exec(text)[1]);
    // Expected: the sequence number of the segment that starts at the first PDT, derived from the channel epoch.
    const at = ch.at(pdt0);
    const expectedSeq = ch.seqBase(at.g) + Math.floor(at.offS / SEG + 1e-6);
    await viewer(3, Date.now() + 15000);
    const st = ch.stats();
    return {
      variant, viewers: 2, ffmpegSpawnsWhileTwoViewers: spawnsBefore,
      programsCoveredWhileTwoViewers: new Set(st.events.filter((e) => e.e === 'spawn' && e.t <= lastReq).map((e) => e.g)).size,
      segmentRequests: { segments: segReq.length, twice: segReq.filter(([, n]) => n === 2).length, other: segReq.filter(([, n]) => n !== 2).map(([s, n]) => `${s}:${n}`) },
      lastWindowBefore: before, ffmpegStoppedAfterIdleMs: stopAfterMs, idleS: IDLE,
      cold: { secondsAfterLastRequest: Math.round((t1 - lastReq) / 1000), firstPlaylistMs: coldFirstPlaylistMs, mediaSequence: after.seq, expectedFromEpoch: expectedSeq, discontinuitySequence: Number.isNaN(after.disc) ? null : after.disc, sequenceAdvanceSinceBefore: after.seq - before.first, wallSecondsSinceBefore: Math.round((t1 - before.t) / 1000) },
      disk: { beforeStop: diskBefore, afterStop: diskAfterStop, final: st.disk },
      events: st.events,
    };
  });
  const { events, ...shown } = res;
  console.log(JSON.stringify(shown, null, 2));
  saveResult(`restart-${variant}`, res);
}

async function cmdServe() {
  requireMedia();
  const channels = new Map();
  const epochMs = Math.floor(Date.now() / 60000) * 60000;
  channels.set('A', new Channel({ name: 'A', variant: 'A', epochMs }));
  channels.set('B', new Channel({ name: 'B', variant: 'B', epochMs }));
  const port = +(process.env.PORT ?? 8686);
  const host = process.env.HOST ?? '127.0.0.1';
  await startServer(channels, { port, host });
  for (const sig of ['SIGINT', 'SIGTERM']) process.on(sig, () => { for (const c of channels.values()) c.close(); process.exit(0); });
  console.log(`serving on ${host}:${port} (AHEAD ${AHEAD} s). Pages:`);
  console.log(`  native HLS (Safari): http://<this machine>:${port}/safari?ch=A   and   ?ch=B`);
  console.log(`  hls.js:              http://<this machine>:${port}/page?ch=A     and   ?ch=B`);
  console.log(`  playlists:           http://<this machine>:${port}/ch/A/live.m3u8`);
  const { progs } = resolveSchedule();
  console.log('program boundaries (wall clock, next 10):');
  const ch = channels.get('A');
  const g0 = ch.at(Date.now()).g;
  for (let g = g0 + 1; g <= g0 + 10; g++) console.log(`  ${new Date(ch.boundaryMs(g)).toLocaleTimeString()}  -> program ${g % progs.length} (${progs[g % progs.length].key})`);
  await new Promise(() => {});
}

async function cmdLinux() {
  const ctx = spawnSync('docker', ['info', '--format', '{{.Name}}'], { encoding: 'utf8' });
  if (ctx.status !== 0 || ctx.stdout.trim() !== 'docker-host') {
    const why = ctx.status !== 0 ? 'docker info failed' : 'the current Docker context is not docker-host';
    console.log(`linux: not run (${why})`);
    saveResult('linux', { run: false, reason: why });
    return;
  }
  requireMedia();
  const pwVersion = JSON.parse(fs.readFileSync(path.join(PW_PATH, 'package.json'), 'utf8')).version;
  const image = `mcr.microsoft.com/playwright:v${pwVersion}-noble`;
  const name = `snugshelf-m6-livehls-${crypto.randomBytes(4).toString('hex')}`;
  const d = (args, opt = {}) => {
    const r = spawnSync('docker', args, { encoding: 'utf8', stdio: opt.inherit ? 'inherit' : 'pipe', maxBuffer: 256 * 2 ** 20 });
    if (r.status !== 0 && !opt.ok) throw new Error(`docker ${args.slice(0, 2).join(' ')}: ${(r.stderr ?? '').trim().slice(-400)}`);
    return r;
  };
  const steps = [];
  d(['run', '-d', '--name', name, '--cpus', '4', '--memory', '8g', '--memory-swap', '8g', '--init', image, 'sleep', '14400']);
  try {
    d(['exec', name, 'mkdir', '-p', '/work/spike', '/work/node_modules', '/work/tools/lib']);
    d(['cp', fileURLToPath(import.meta.url), `${name}:/work/m6-livehls.mjs`]);
    d(['cp', MEDIA, `${name}:/work/spike/media`]);
    for (const mod of ['playwright', 'playwright-core']) d(['cp', path.join(path.dirname(PW_PATH), mod), `${name}:/work/node_modules/${mod}`]);
    d(['cp', HLSJS, `${name}:/work/hls.min.js`]);
    d(['cp', path.join(repo, 'tools', 'install-jellyfin-ffmpeg.sh'), `${name}:/work/tools/install-jellyfin-ffmpeg.sh`]);
    d(['cp', path.join(repo, 'tools', 'lib', 'apt-repo.sh'), `${name}:/work/tools/lib/apt-repo.sh`]);
    d(['exec', name, 'bash', '-c', 'export DEBIAN_FRONTEND=noninteractive; apt-get update -qq && apt-get install -y -qq time >/dev/null && bash /work/tools/install-jellyfin-ffmpeg.sh >/dev/null'], { inherit: true });
    const env = ['-e', 'SPIKE_DIR=/work/spike', '-e', 'PW_PATH=/work/node_modules/playwright', '-e', 'HLSJS=/work/hls.min.js', '-e', `AHEAD=${AHEAD}`, '-e', `LEAD=${LEAD}`];
    const cmds = (process.env.LINUX_CMDS ?? 'cpu;lead;initcheck;browser webkit A;browser webkit B;browser webkit Bshift;tunein webkit A;tunein webkit B').split(';').map((c) => c.trim().split(/\s+/));
    for (const c of cmds) {
      const t0 = Date.now();
      const r = d(['exec', ...env, name, 'node', '/work/m6-livehls.mjs', ...c], { inherit: true, ok: true });
      steps.push({ cmd: c.join(' '), exit: r.status, minutes: r1((Date.now() - t0) / 60000) });
    }
    fs.mkdirSync(path.join(RESULTS, 'linux'), { recursive: true });
    d(['cp', `${name}:/work/spike/results/.`, path.join(RESULTS, 'linux')]);
  } finally {
    d(['rm', '-f', name], { ok: true });
  }
  table(steps);
  saveResult('linux', { run: true, image, cpus: 4, memory: '8g', steps });
}

const [cmd, a1, a2] = process.argv.slice(2);
console.log(`machine: ${MACHINE.cpu}, ${MACHINE.cores} cores (cap ${MACHINE.capCores}), ${MACHINE.memGiB} GiB (cap ${MACHINE.capMemGiB}), ${MACHINE.os}; ${FF.version}`);
switch (cmd) {
  case 'media': await cmdMedia(); break;
  case 'cpu': await cmdCpu(); break;
  case 'lead': await cmdLead(); break;
  case 'initcheck': await cmdInitcheck(); break;
  case 'restart': await cmdRestart(a1 ?? 'A'); break;
  case 'browser': await cmdBrowser(a1 ?? 'chromium', a2 ?? 'A', process.env.WINDOWS ? process.env.WINDOWS.split(',').map(Number) : undefined); break;
  case 'tunein': await cmdTunein(a1 ?? 'chromium', a2 ?? 'A'); break;
  case 'serve': await cmdServe(); break;
  case 'linux': await cmdLinux(); break;
  case 'all':
    await cmdMedia(); await cmdCpu(); await cmdLead(); await cmdInitcheck();
    for (const v of ['A', 'B']) await cmdRestart(v);
    for (const b of ['chromium', 'webkit']) for (const v of ['A', 'B']) { await cmdBrowser(b, v); await cmdTunein(b, v); }
    await cmdLinux();
    break;
  default:
    console.log('usage: node tools/spikes/m6-livehls.mjs <media|cpu|lead|initcheck|restart A|B|browser chromium|webkit A|B|Amismatch|Ashift|Bshift|tunein chromium|webkit A|B|serve|linux|all>');
    process.exit(cmd ? 2 : 0);
}
process.exit(0);
