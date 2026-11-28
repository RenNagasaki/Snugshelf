import { describe, expect, it } from 'vitest';
import type { HomeView, ItemCard } from '../ui/items';
import { carouselStep, continueCards, featuredCards, freshHubs, otherHubs, remainingMinutes } from './home';

type Hub = HomeView['hubs'][number];

const card = (id: string, kind: ItemCard['kind']): ItemCard => ({
  id,
  libraryId: 'lib',
  kind,
  title: id,
  year: null,
  indexNumber: null,
  parentIndexNumber: null,
  showId: null,
  showTitle: null,
  poster: null,
  userState: { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null },
});

const hub = (key: string, libraryId: string | null, items: ItemCard[]): Hub => ({ key, libraryId, items });

describe('freshHubs', () => {
  it('keeps one recently added hub per library in server order and drops empty ones', () => {
    const hubs = [
      hub('recently-added', 'a', [card('m1', 'movie')]),
      hub('continue-watching', null, [card('c1', 'movie')]),
      hub('recently-added', 'b', []),
      hub('recently-added', 'c', [card('s1', 'show')]),
    ];

    expect(freshHubs(hubs).map((h) => h.libraryId)).toEqual(['a', 'c']);
  });
});

describe('featuredCards', () => {
  it('takes the cards of the featured hub', () => {
    const hubs = [hub('recently-added', 'a', [card('m1', 'movie')]), hub('featured', null, [card('s1', 'show'), card('m1', 'movie')])];

    expect(featuredCards(hubs).map((c) => c.id)).toEqual(['s1', 'm1']);
  });

  it('is empty without it', () => {
    expect(featuredCards([hub('recently-added', 'a', [card('m1', 'movie')])])).toEqual([]);
  });
});

describe('carouselStep', () => {
  it('wraps around in both directions', () => {
    expect(carouselStep(4, 1, 5)).toBe(0);
    expect(carouselStep(0, -1, 5)).toBe(4);
    expect(carouselStep(2, 1, 5)).toBe(3);
  });

  it('stays at 0 without slides', () => {
    expect(carouselStep(0, 1, 0)).toBe(0);
  });
});

describe('continueCards and otherHubs', () => {
  const hubs = [
    hub('recently-added', 'a', [card('m1', 'movie')]),
    hub('continue-watching', null, [card('c1', 'movie'), card('c2', 'episode')]),
    hub('next-up', null, [card('n1', 'episode')]),
    hub('soon-deleted', null, [card('d1', 'movie')]),
    hub('featured', null, [card('m1', 'movie')]),
  ];

  it('splits the hubs into their blocks', () => {
    expect(continueCards(hubs).map((c) => c.id)).toEqual(['c1', 'c2']);
    expect(otherHubs(hubs).map((h) => h.key)).toEqual(['next-up', 'soon-deleted']);
  });

  it('has no continue cards without the hub', () => {
    expect(continueCards([])).toEqual([]);
  });
});

describe('remainingMinutes', () => {
  const ticks = (seconds: number) => seconds * 10_000_000;

  it('rounds the rest up to whole minutes', () => {
    expect(remainingMinutes(ticks(3600), 3600 + 18 * 60)).toBe(18);
    expect(remainingMinutes(ticks(3600), 3600 + 18 * 60 + 1)).toBe(19);
  });

  it('shows at least one minute shortly before the end', () => {
    expect(remainingMinutes(ticks(3599), 3600)).toBe(1);
  });

  it('is null without runtime or at the end', () => {
    expect(remainingMinutes(ticks(10), null)).toBeNull();
    expect(remainingMinutes(ticks(10), 0)).toBeNull();
    expect(remainingMinutes(ticks(3600), 3600)).toBeNull();
    expect(remainingMinutes(ticks(4000), 3600)).toBeNull();
  });

  it('accepts numbers as strings (int64 from the API)', () => {
    expect(remainingMinutes(String(ticks(0)), '600')).toBe(10);
  });
});
