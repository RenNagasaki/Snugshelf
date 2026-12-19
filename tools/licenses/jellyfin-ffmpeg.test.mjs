// node --test tools/licenses/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { resolve } from 'node:path';
import { ffmpegSourceUrl, ffmpegTag, gitFetchUrl, parseBuildSources, readFfmpegVersion } from './jellyfin-ffmpeg.mjs';

const root = resolve(import.meta.dirname, '../..');

test('version comes from install-jellyfin-ffmpeg.sh and maps to the upstream tag', () => {
  const version = readFfmpegVersion(root);
  assert.match(version, /^\d+\.\d+\.\d+-\d+-noble$/);
  assert.equal(ffmpegTag('8.1.3-2-noble'), 'v8.1.3-2');
});

test('source url defaults to the upstream tag', () => {
  assert.equal(ffmpegSourceUrl('8.1.3-2-noble', {}), 'https://github.com/jellyfin/jellyfin-ffmpeg/tree/v8.1.3-2');
  assert.equal(ffmpegSourceUrl('8.1.3-2-noble', { SNUGSHELF_FFMPEG_SOURCE_URL: '  ' }), 'https://github.com/jellyfin/jellyfin-ffmpeg/tree/v8.1.3-2');
});

test('SNUGSHELF_FFMPEG_SOURCE_URL replaces it, with {version} and {tag}', () => {
  const env = { SNUGSHELF_FFMPEG_SOURCE_URL: 'https://example.org/releases/{tag}/jellyfin-ffmpeg-{version}-source.tar.xz' };
  assert.equal(ffmpegSourceUrl('8.1.3-2-noble', env), 'https://example.org/releases/v8.1.3-2/jellyfin-ffmpeg-8.1.3-2-noble-source.tar.xz');
});

test('git clones of code.videolan.org go to the official GitHub mirror, everything else stays', () => {
  assert.equal(gitFetchUrl('https://code.videolan.org/videolan/dav1d.git'), 'https://github.com/videolan/dav1d.git');
  assert.equal(gitFetchUrl('https://github.com/intel/libva.git'), 'https://github.com/intel/libva.git');
});

const sample = `
prepare_extra_common() {
    case \${ARCH} in
        'amd64')
            CMAKE_TOOLCHAIN_OPT="-DCMAKE_TOOLCHAIN_FILE=\${SOURCE_DIR}/toolchain-\${ARCH}.cmake"
    esac
    iconv_ver="1.19"
    iconv_link="https://ftpmirror.gnu.org/gnu/libiconv/libiconv-\${iconv_ver}.tar.gz"
    wget \${iconv_link} -O iconv.tar.gz
    # wget https://example.org/commented-out.tar.gz -O x.tar.gz
    libxml2_ver="v2.15.3"
    git clone -b \${libxml2_ver} --depth=1 https://github.com/GNOME/libxml2.git
    git clone -b v1.2.0 --depth=1 https://github.com/xiph/theora.git
    pushd theora
    wget -q -O - https://github.com/xiph/theora/commit/3ae2669.patch | git apply
    git clone -b release-3.0.6 --recursive --depth=1 https://github.com/sekrit-twc/zimg.git
    git clone -b v2026.2 --depth=1 https://github.com/google/shaderc.git
    pushd shaderc
    ./utils/git-sync-deps
    git clone --depth=1 https://github.com/intel/intel-vaapi-driver.git
    git clone -b jellyfin-mpp-next --depth=1 https://github.com/nyanmisaka/rk-mirrors.git rkmpp
}
`;

test('parses clones, downloads, patches and git-sync-deps', () => {
  const s = parseBuildSources(sample);
  assert.deepEqual(s.map((x) => [x.kind, x.name, x.ref]), [
    ['file', 'libiconv-1.19.tar.gz', undefined],
    ['git', 'libxml2', 'v2.15.3'],
    ['git', 'theora', 'v1.2.0'],
    ['patch', 'theora-3ae2669.patch', undefined],
    ['git', 'zimg', 'release-3.0.6'],
    ['git', 'shaderc', 'v2026.2'],
    ['git', 'intel-vaapi-driver', undefined],
    ['git', 'rkmpp', 'jellyfin-mpp-next'],
  ]);
  assert.equal(s[0].url, 'https://ftpmirror.gnu.org/gnu/libiconv/libiconv-1.19.tar.gz');
  assert.equal(s[3].target, 'theora');
  assert.equal(s[4].recursive, true);
  assert.equal(s[5].syncDeps, true);
  assert.equal(s[7].url, 'https://github.com/nyanmisaka/rk-mirrors.git');
});

test('an unknown download command or variable fails instead of being skipped', () => {
  assert.throws(() => parseBuildSources('curl -L https://example.org/x.tar.gz | tar -x'), /unrecognised download command/);
  assert.throws(() => parseBuildSources('wget ${missing_link} -O x.tar.gz'), /unknown variable/);
  assert.throws(() => parseBuildSources('git clone --filter=blob:none https://example.org/x.git'), /unsupported git clone option/);
  assert.throws(() => parseBuildSources('wget -q -O - https://example.org/a.patch | git apply'), /patch before any git clone/);
});
