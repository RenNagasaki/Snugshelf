import { describe, expect, it } from 'vitest';
import { collectSlots } from './slots';

const C = () => null;

describe('collectSlots', () => {
  it('führt die Slots aller Bereiche zusammen, je Slot nach order', () => {
    const slots = collectSlots([{ actions: [{ order: 20, Component: C }] }, { actions: [{ order: 10, Component: C }], header: [{ order: 10, Component: C }] }, {}]);
    expect(slots.actions.map((e) => e.order)).toEqual([10, 20]);
    expect(slots.header).toHaveLength(1);
    expect(slots.panels).toEqual([]);
    expect(slots.cardActions).toEqual([]);
  });

  it('wirft bei doppelter order in einem Slot', () => {
    expect(() => collectSlots([{ panels: [{ order: 10, Component: C }] }, { panels: [{ order: 10, Component: C }] }])).toThrow(/panels/);
  });
});
