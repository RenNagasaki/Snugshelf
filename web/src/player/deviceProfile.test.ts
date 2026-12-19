import { describe, expect, it } from 'vitest';
import { detectDeviceProfile, type MediaCapabilities } from './deviceProfile';

/**
 * Fähigkeiten aus Listen: `mse` für `isTypeSupported`, `native` für `canPlayType`. Ein Eintrag passt genau, mit `codecs`
 * oder einem abschließenden `/` als Präfix (wie ein Browser, der `video/mp4` kann, aber nicht jeden Codec darin).
 */
function caps(mse: string[], native: string[], hdr = false): MediaCapabilities {
  const matches = (list: string[], type: string) =>
    list.some((entry) => type === entry || ((entry.includes('codecs') || entry.endsWith('/')) && type.startsWith(entry)));
  return {
    isTypeSupported: (type) => matches(mse, type),
    canPlayType: (type) => (matches(native, type) ? 'probably' : ''),
    matchMedia: (query) => ({ matches: hdr && query === '(dynamic-range: high)' }),
  };
}

const chromeLike = caps(
  ['video/mp4; codecs="avc1.640033', 'video/mp4; codecs="avc1.64001F', 'audio/mp4; codecs="mp4a.40.2', 'audio/mp4; codecs="opus', 'video/webm; codecs="vp09'],
  ['video/mp4', 'video/webm', 'audio/mpeg'],
);

describe('detectDeviceProfile', () => {
  it('liefert ein Profil wie ein Chrome ohne HEVC', () => {
    const profile = detectDeviceProfile(chromeLike, 8);
    expect(profile.containers).toEqual(['mp4', 'webm', 'hls-fmp4']);
    expect(profile.video).toEqual([
      { codec: 'h264', maxLevel: '5.1', profiles: ['Constrained Baseline', 'Baseline', 'Main', 'High', 'Progressive High', 'Constrained High'], maxBitDepth: 8 },
      { codec: 'vp9', profiles: ['Profile 0', 'Profile 2'], maxBitDepth: 10 },
    ]);
    expect(profile.audio).toEqual([{ codec: 'aac', maxChannels: 6 }, { codec: 'opus', maxChannels: 8 }, { codec: 'mp3', maxChannels: 8 }]);
    expect(profile.subtitles).toEqual({ text: ['webvtt'], image: false });
    expect(profile.maxBitrate).toBeUndefined();
  });

  it('nennt MKV nie und HLS auch nativ (Safari)', () => {
    const profile = detectDeviceProfile(caps([], ['video/mp4', 'application/vnd.apple.mpegurl', 'video/x-matroska', 'video/mp4; codecs="avc1.64002A']));
    expect(profile.containers).toEqual(['mp4', 'hls-fmp4']);
    expect(profile.video).toEqual([{ codec: 'h264', maxLevel: '4.2', profiles: ['Constrained Baseline', 'Baseline', 'Main', 'High', 'Progressive High', 'Constrained High'], maxBitDepth: 8 }]);
  });

  it('meldet HDR für HEVC nur mit Main 10 und HDR-Bildschirm', () => {
    const hevc = ['video/mp4; codecs="hvc1.1.6', 'video/mp4; codecs="hvc1.2.4'];
    const main10 = { codec: 'hevc', profiles: ['Main', 'Main Still Picture', 'Main 10'], maxBitDepth: 10 };
    expect(detectDeviceProfile(caps(hevc, [], true)).video).toEqual([{ ...main10, hdr: ['hdr10', 'hlg'] }]);
    expect(detectDeviceProfile(caps(hevc, [], false)).video).toEqual([main10]);
    expect(detectDeviceProfile(caps(['video/mp4; codecs="hvc1.1.6'], [], true)).video).toEqual([
      { codec: 'hevc', profiles: ['Main', 'Main Still Picture'], maxBitDepth: 8 },
    ]);
  });

  it('nimmt Baseline, wenn High nicht geht, und ist ohne Fähigkeiten leer', () => {
    expect(detectDeviceProfile(caps(['video/mp4; codecs="avc1.42E01E'], [])).video).toEqual([
      { codec: 'h264', maxLevel: '3.0', profiles: ['Constrained Baseline', 'Baseline'], maxBitDepth: 8 },
    ]);
    const empty = detectDeviceProfile({});
    expect(empty.containers).toEqual([]);
    expect(empty.video).toEqual([]);
    expect(empty.audio).toEqual([]);
  });

  it('meldet 10 Bit nur mit dem Codec-String des 10-Bit-Profils', () => {
    const high10 = detectDeviceProfile(caps(['video/mp4; codecs="avc1.640033', 'video/mp4; codecs="avc1.6E0028'], []));
    expect(high10.video?.[0]?.profiles).toContain('High 10');
    expect(high10.video?.[0]?.maxBitDepth).toBe(10);
    expect(detectDeviceProfile(caps(['video/webm; codecs="vp09.00'], [])).video).toEqual([{ codec: 'vp9', profiles: ['Profile 0'], maxBitDepth: 8 }]);
    expect(detectDeviceProfile(caps(['video/mp4; codecs="av01.0.08M.08'], [])).video).toEqual([{ codec: 'av1', profiles: ['Main'], maxBitDepth: 8 }]);
  });

  const everyAudio = caps(['audio/'], ['audio/']);
  const channelsOf = (channels?: number) =>
    Object.fromEntries((detectDeviceProfile(everyAudio, channels).audio ?? []).map((a) => [a.codec, a.maxChannels]));

  it('reports a stereo output as 2 channels for every audio codec', () => {
    expect(channelsOf(2)).toEqual({ aac: 2, opus: 2, mp3: 2, flac: 2, ac3: 2, eac3: 2, vorbis: 2 });
  });

  it('caps an 8-channel output at the codec limit of aac and ac3 only', () => {
    expect(channelsOf(8)).toEqual({ aac: 6, opus: 8, mp3: 8, flac: 8, ac3: 6, eac3: 8, vorbis: 8 });
    expect(channelsOf(6)).toEqual({ aac: 6, opus: 6, mp3: 6, flac: 6, ac3: 6, eac3: 6, vorbis: 6 });
  });

  it('falls back to stereo when the output channel count is unknown', () => {
    const stereo = { aac: 2, opus: 2, mp3: 2, flac: 2, ac3: 2, eac3: 2, vorbis: 2 };
    expect(channelsOf(0)).toEqual(stereo);
    expect(channelsOf(Number.NaN)).toEqual(stereo);
    // jsdom has no AudioContext, so the detected default output is unknown as well.
    expect(channelsOf()).toEqual(stereo);
  });

  it('kennt nur Werte aus dem Vokabular des Servers', () => {
    const all = caps(['video/', 'audio/'], ['video/', 'audio/', 'application/vnd.apple.mpegurl'], true);
    const profile = detectDeviceProfile(all);
    const containers = ['mp4', 'mkv', 'webm', 'ts', 'avi', 'hls-fmp4'];
    const videoCodecs = ['h264', 'hevc', 'av1', 'vp9', 'mpeg2', 'mpeg4', 'vc1'];
    const audioCodecs = ['aac', 'ac3', 'eac3', 'truehd', 'dts', 'opus', 'flac', 'mp3', 'vorbis', 'pcm'];
    expect(profile.containers?.every((c) => containers.includes(c))).toBe(true);
    expect(profile.video?.every((v) => videoCodecs.includes(v.codec))).toBe(true);
    expect(profile.audio?.every((a) => audioCodecs.includes(a.codec))).toBe(true);
    const known: Record<string, string[]> = {
      h264: ['Baseline', 'Constrained Baseline', 'Main', 'High', 'Progressive High', 'Constrained High', 'High 10'],
      hevc: ['Main', 'Main 10', 'Main Still Picture'],
      av1: ['Main'],
      vp9: ['Profile 0', 'Profile 2'],
    };
    expect(profile.video?.every((v) => (v.profiles ?? []).every((p) => known[v.codec]?.includes(p)))).toBe(true);
    expect(profile.audio?.map((a) => a.codec)).toEqual(['aac', 'opus', 'mp3', 'flac', 'ac3', 'eac3', 'vorbis']);
  });
});
