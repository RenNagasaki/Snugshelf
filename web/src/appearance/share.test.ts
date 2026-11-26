import { describe, expect, it } from 'vitest';
import { defaultAppearance, type AppearanceInput } from '../ui/appearance';
import { exportAppearance, importAppearance, sameAppearance } from './share';

const custom: AppearanceInput = { accent: 'coral', mode: 'light', corners: 'square', headings: 'neutral', serverName: 'Kino', homeHero: false };

describe('exportAppearance / importAppearance', () => {
  it('round-trips every value', () => {
    expect(importAppearance(exportAppearance(custom))).toEqual({ ok: true, value: custom });
  });

  it('writes format and version for other servers', () => {
    expect(JSON.parse(exportAppearance(custom))).toEqual({ format: 'snugshelf-appearance', version: 1, ...custom });
  });

  it('rejects broken JSON, other formats and newer versions', () => {
    expect(importAppearance('{')).toEqual({ ok: false });
    expect(importAppearance('null')).toEqual({ ok: false });
    expect(importAppearance('"text"')).toEqual({ ok: false });
    expect(importAppearance(JSON.stringify({ ...custom, format: 'other', version: 1 }))).toEqual({ ok: false });
    expect(importAppearance(JSON.stringify({ ...custom, version: 1 }))).toEqual({ ok: false });
    expect(importAppearance(JSON.stringify({ ...custom, format: 'snugshelf-appearance', version: 2 }))).toEqual({ ok: false });
  });

  it('falls back to the default for unknown keys and cuts a long name', () => {
    const file = JSON.stringify({ format: 'snugshelf-appearance', version: 1, accent: 'neon', mode: 'dark', corners: 'round', headings: 'comic', serverName: 'x'.repeat(70), homeHero: 'yes' });

    expect(importAppearance(file)).toEqual({
      ok: true,
      value: { accent: 'lilac', mode: 'dark', corners: 'round', headings: 'expressive', serverName: 'x'.repeat(60), homeHero: true },
    });
  });

  it('treats a blank name as the product name', () => {
    const file = JSON.stringify({ format: 'snugshelf-appearance', version: 1, ...custom, serverName: '   ' });

    expect(importAppearance(file)).toEqual({ ok: true, value: { ...custom, serverName: null } });
  });
});

describe('sameAppearance', () => {
  it('compares all values', () => {
    expect(sameAppearance(custom, { ...custom })).toBe(true);
    expect(sameAppearance(custom, { ...custom, homeHero: true })).toBe(false);
    expect(sameAppearance(custom, { ...custom, serverName: 'Kino 2' })).toBe(false);
    expect(sameAppearance(defaultAppearance, { ...defaultAppearance, accent: 'mint' })).toBe(false);
  });

  it('ignores whitespace around the name', () => {
    expect(sameAppearance(custom, { ...custom, serverName: '  Kino ' })).toBe(true);
  });
});
