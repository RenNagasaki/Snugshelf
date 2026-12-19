import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { collectSlots, itemSlotProps } from '../item/slots';
import { slots } from '../routes/cleanup';
import type { ItemDetail } from '../ui/items';
import { CleanupBanner } from './CleanupSlots';

const item = (cleanupBadge: ItemDetail['cleanup']) => ({ id: 'item-1', title: 'Film', externalIds: {}, cleanup: cleanupBadge }) as unknown as ItemDetail;

describe('Bereich cleanup (M4 Welle 0c)', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  afterEach(() => {
    cleanup();
  });

  it('Banner zeigt Datum, eigene Markierung, Admin-Schutz und Regeln', () => {
    render(<CleanupBanner {...itemSlotProps(item({ deleteAt: '2030-01-02T12:00:00Z', action: 'moveToTrash', keptByMe: true, keptByMeUntil: null, locked: true, ruleNames: ['Alt'] }))} />);
    const banner = screen.getByRole('status');
    expect(banner.textContent).toContain(new Date('2030-01-02T12:00:00Z').toLocaleDateString('en'));
    expect(banner.textContent).toContain('You keep this item.');
    expect(banner.textContent).toContain('An admin lock prevents deletion.');
    expect(banner.textContent).toContain('Rules: Alt');
  });

  it('ohne Kandidat kein Banner', () => {
    render(<CleanupBanner {...itemSlotProps(item(null))} />);
    render(<CleanupBanner {...itemSlotProps(item({ deleteAt: null, action: null, keptByMe: true, keptByMeUntil: null, locked: false, ruleNames: null }))} />);
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('trägt banner und actions bei, ohne mit anderen Bereichen zu kollidieren', () => {
    const collected = collectSlots([slots]);
    expect(collected.banner).toHaveLength(1);
    expect(collected.actions).toHaveLength(1);
  });
});
