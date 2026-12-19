import { describe, expect, it } from 'vitest';
import { themeVolumeFor } from './presentation';
import { themeGain } from './ThemeMusic';

describe('themeVolumeFor (D125)', () => {
  const on = { themeMusicEnabled: true, themeVolume: '40' };

  it('plays with the server volume when server and user allow it', () => {
    expect(themeVolumeFor(on, { themeMusic: true })).toBe(40);
    expect(themeVolumeFor(on, { themeMusic: null })).toBe(40);
  });

  it('stays silent when the server or the user switched it off', () => {
    expect(themeVolumeFor({ ...on, themeMusicEnabled: false }, { themeMusic: true })).toBeNull();
    expect(themeVolumeFor(on, { themeMusic: false })).toBeNull();
  });

  it('stays silent until both are loaded', () => {
    expect(themeVolumeFor(undefined, { themeMusic: true })).toBeNull();
    expect(themeVolumeFor(on, undefined)).toBeNull();
  });
});

describe('themeGain', () => {
  it('maps 0..100 to 0..1 and clamps', () => {
    expect(themeGain(50)).toBe(0.5);
    expect(themeGain(-5)).toBe(0);
    expect(themeGain(150)).toBe(1);
  });
});
