import type { i18n as I18n } from 'i18next';
import { beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { programTitle } from './programTitle';

let i18n: I18n;

beforeAll(async () => {
  i18n = await initI18n(['en']);
});

describe('programTitle', () => {
  it.each([
    { name: 'a content program keeps its title', program: { itemId: 'item-1', role: 'content', title: 'Big Buck Bunny' }, expected: 'Big Buck Bunny' },
    { name: 'an item-less fallback group reads as filler despite a title', program: { itemId: null, role: 'fallback', title: 'Padding' }, expected: 'Filler' },
    { name: 'an empty title reads as filler', program: { itemId: 'item-2', role: 'content', title: '' }, expected: 'Filler' },
    { name: 'a fallback with an item keeps its title', program: { itemId: 'item-3', role: 'fallback', title: 'Loop clip' }, expected: 'Loop clip' },
  ] as const)('$name', ({ program, expected }) => {
    expect(programTitle(i18n.t, program)).toBe(expected);
  });
});
