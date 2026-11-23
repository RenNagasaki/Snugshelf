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
    const profile = detectDeviceProfile(chromeLike);
    expect(profile.containers).toEqual(['mp4', 'webm', 'hls-fmp4']);
    expect(profile.video).toEqual([{ codec: 'h264', maxLevel: '5.1' }, { codec: 'vp9' }]);
    expect(profile.audio).toEqual([{ codec: 'aac', maxChannels: 6 }, { codec: 'opus' }, { codec: 'mp3' }]);
    expect(profile.subtitles).toEqual({ text: ['webvtt'], image: false });
    expect(profile.maxBitrate).toBeUndefined();
  });

  it('nennt MKV nie und HLS auch nativ (Safari)', () => {
    const profile = detectDeviceProfile(caps([], ['video/mp4', 'application/vnd.apple.mpegurl', 'video/x-matroska', 'video/mp4; codecs="avc1.64002A']));
    expect(profile.containers).toEqual(['mp4', 'hls-fmp4']);
    expect(profile.video).toEqual([{ codec: 'h264', maxLevel: '4.2' }]);
  });

  it('meldet HDR für HEVC nur mit Main 10 und HDR-Bildschirm', () => {
    const hevc = ['video/mp4; codecs="hvc1.1.6', 'video/mp4; codecs="hvc1.2.4'];
    expect(detectDeviceProfile(caps(hevc, [], true)).video).toEqual([{ codec: 'hevc', hdr: ['hdr10', 'hlg'] }]);
    expect(detectDeviceProfile(caps(hevc, [], false)).video).toEqual([{ codec: 'hevc' }]);
    expect(detectDeviceProfile(caps(['video/mp4; codecs="hvc1.1.6'], [], true)).video).toEqual([{ codec: 'hevc' }]);
  });

  it('nimmt Baseline, wenn High nicht geht, und ist ohne Fähigkeiten leer', () => {
    expect(detectDeviceProfile(caps(['video/mp4; codecs="avc1.42E01E'], [])).video).toEqual([{ codec: 'h264', maxLevel: '3.0' }]);
    const empty = detectDeviceProfile({});
    expect(empty.containers).toEqual([]);
    expect(empty.video).toEqual([]);
    expect(empty.audio).toEqual([]);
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
    expect(profile.audio?.map((a) => a.codec)).toEqual(['aac', 'opus', 'mp3', 'flac', 'ac3', 'eac3', 'vorbis']);
  });
});
