import { act, cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { ListBones, Skeleton, skeletonDelayMs } from './Skeleton';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('Skeleton (D128 Stufe 3)', () => {
  it('belegt den Platz sofort, wird aber erst nach der Verzögerung sichtbar', () => {
    vi.useFakeTimers();
    const { container } = render(
      <Skeleton>
        <ListBones rows={2} />
      </Skeleton>,
    );
    const frame = container.firstElementChild;
    expect(frame?.querySelectorAll('.bone-list-row')).toHaveLength(2);
    expect(frame?.classList.contains('skeleton-shown')).toBe(false);
    act(() => {
      vi.advanceTimersByTime(skeletonDelayMs - 1);
    });
    expect(frame?.classList.contains('skeleton-shown')).toBe(false);
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(frame?.classList.contains('skeleton-shown')).toBe(true);
    expect(frame?.getAttribute('aria-busy')).toBe('true');
    expect(screen.getByText('Loading …')).toBeDefined();
  });
});
