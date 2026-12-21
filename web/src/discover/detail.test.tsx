import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { json, me, problem, renderWith, writes, type Handler } from '../requests/testHarness';
import type { DiscoverDetails } from './discover';
import { DiscoverDetailPage } from './DiscoverDetailPage';
import { collectSlots, ItemSlotsContext, type ItemSlotProps } from '../item/slots';
import { ItemRequestAction } from '../requests/RequestButton';
import type { DiscoverListsView } from './catalogueLists';
import { bookProvider, noLists, tmdbLists, tmdbProvider } from './testCatalogueLists';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const iconOf = (button: HTMLElement) => [button.textContent, button.getAttribute('data-tip'), button.querySelector('path')?.getAttribute('d')];

const detailsPath = '/api/v1/discover/movie/tmdb%3A603/details';

function details(over: Partial<DiscoverDetails> = {}): DiscoverDetails {
  return {
    kind: 'movie',
    catalogueId: 'tmdb:603',
    title: 'The Matrix',
    originalTitle: 'Matrix',
    year: 1999,
    tagline: 'Welcome to the Real World.',
    overview: 'A hacker learns the truth.',
    genres: ['Action', 'Science Fiction'],
    runtimeMinutes: 136,
    contentRating: 'R',
    ageRating: 16,
    rating: 82,
    voteCount: 25123,
    posterUrl: 'api/v1/images/tmdb/w780/poster.jpg?st=p1',
    backdropUrl: 'api/v1/images/tmdb/w1280/back.jpg?st=b1',
    gallery: [
      { kind: 'backdrop', thumbUrl: 'api/v1/images/tmdb/w300/b1.jpg?st=1', url: 'api/v1/images/tmdb/w1280/b1.jpg?st=1', width: 1920, height: 1080 },
      { kind: 'backdrop', thumbUrl: 'api/v1/images/tmdb/w300/b2.jpg?st=2', url: 'api/v1/images/tmdb/w1280/b2.jpg?st=2', width: 1920, height: 1080 },
      { kind: 'poster', thumbUrl: 'api/v1/images/tmdb/w185/p1.jpg?st=3', url: 'api/v1/images/tmdb/w780/p1.jpg?st=3', width: 1000, height: 1500 },
    ],
    trailers: [
      { key: 'vKQi3bBA1y8', name: 'Official Trailer', type: 'Trailer', language: 'en' },
      { key: 'm8e-FF8MsqU', name: null, type: 'Teaser', language: 'en' },
    ],
    cast: [{ personId: 'p-keanu', name: 'Keanu Reeves', kind: 'actor', role: 'Neo', photoUrl: null }],
    crew: [
      { personId: 'p-lana', name: 'Lana Wachowski', kind: 'director', role: 'Director, Writer', photoUrl: null },
      { personId: 'p-joel', name: 'Joel Silver', kind: 'producer', role: null, photoUrl: null },
    ],
    itemId: null,
    watchlist: false,
    availability: { standard: { state: 'none' }, uhd: { state: 'none' } },
    ...over,
  };
}

const requestSlots = collectSlots([{ actions: [{ order: 25, Component: ItemRequestAction }] }]);

function show(
  options: {
    readonly body?: DiscoverDetails;
    readonly embed?: boolean;
    readonly kind?: string;
    readonly handler?: Handler;
    readonly slots?: ReturnType<typeof collectSlots>;
    readonly lists?: DiscoverListsView;
  } = {},
) {
  const kind = options.kind ?? 'movie';
  return renderWith(
    function Page() {
      return (
        <ItemSlotsContext.Provider value={options.slots ?? requestSlots}>
          <DiscoverDetailPage kind={kind} catalogueId="tmdb:603" />
        </ItemSlotsContext.Provider>
      );
    },
    {
      ...(options.handler === undefined ? {} : { handler: options.handler }),
      routes: {
        [detailsPath]: options.body ?? details(),
        ...(options.lists === undefined ? {} : { '/api/v1/discover/lists': options.lists }),
        '/api/v1/users/me': me(),
        '/api/v1/playback/presentation': { backdropEnabled: true, themeMusicEnabled: false, themeVolume: 0, trailerEmbedEnabled: options.embed ?? true },
      },
    },
  );
}

const fact = (label: string) => screen.getByText(label, { selector: 'dt' }).nextElementSibling?.textContent;

function violation(directive: string) {
  const event = new Event('securitypolicyviolation');
  Object.defineProperty(event, 'effectiveDirective', { value: directive });
  act(() => {
    document.dispatchEvent(event);
  });
}

describe('Discover detail page (D149)', () => {
  it('shows the facts like the item page, tagline, overview and the shelf link', async () => {
    show({ body: details({ itemId: 'i1', availability: { standard: { state: 'available' }, uhd: { state: 'none' } } }) });

    expect(await screen.findByRole('heading', { level: 2, name: 'The Matrix' })).toBeDefined();
    expect(screen.getByText('Movie').className).toBe('eyebrow');
    expect(screen.getByText('Matrix').className).toBe('item-original');
    expect(fact('Year')).toBe('1999');
    expect(fact('Runtime')).toBe('2 h 16 min');
    expect(fact('Age rating')).toBe('R');
    expect(fact('TMDB rating')).toBe('8.2 (25,123 votes)');
    expect(fact('Genres')).toBe('Action, Science Fiction');
    expect(screen.getByText('Welcome to the Real World.')).toBeDefined();
    expect(screen.getByText('A hacker learns the truth.')).toBeDefined();
    expect(screen.getByText('On your shelf')).toBeDefined();
    expect(screen.getByRole('link', { name: 'View on the shelf' }).getAttribute('href')).toBe('/item/i1');
    expect(screen.getByRole('img', { name: 'Poster of The Matrix' }).getAttribute('src')).toBe('/base/api/v1/images/tmdb/w780/poster.jpg?st=p1');
  });

  it('names the catalogue provider of the title in the source line, YouTube only with trailers', async () => {
    show({ lists: tmdbLists });
    expect(await screen.findByText('Titles, images and cast from TMDB, trailers from YouTube.')).toBeDefined();
    cleanup();

    show({ lists: { providers: [bookProvider, { ...tmdbProvider, label: 'The Movie Database' }] }, body: details({ trailers: [] }) });
    expect(await screen.findByText('Titles, images and cast from The Movie Database.')).toBeDefined();
  });

  it('leaves the source line out while the provider of the title is not listed', async () => {
    for (const lists of [{ providers: [bookProvider] }, noLists]) {
      // The details answer only after the lists answered, so the page has both when the heading shows.
      let listsAnswered: () => void = () => undefined;
      const answered = new Promise<void>((resolve) => {
        listsAnswered = resolve;
      });
      show({
        handler: (call) => {
          if (call.path === '/api/v1/discover/lists') {
            listsAnswered();
            return json(lists);
          }
          return call.path === detailsPath ? answered.then(() => json(details())) : undefined;
        },
      });
      expect(await screen.findByRole('heading', { level: 2, name: 'The Matrix' })).toBeDefined();
      expect(screen.queryByText(/Titles, images and cast from/)).toBeNull();
      cleanup();
    }
  });

  it('renders the item slots with the title and without an item, and leads back to Discover when opened directly', async () => {
    const seen: ItemSlotProps[] = [];
    const Probe = (props: ItemSlotProps) => {
      seen.push(props);
      return <p>probe {props.item === undefined ? 'no item' : 'item'}</p>;
    };
    show({ slots: collectSlots([{ actions: [{ order: 10, Component: Probe }], panels: [{ order: 10, Component: Probe }], banner: [{ order: 10, Component: Probe }] }]) });
    await screen.findByRole('heading', { level: 2, name: 'The Matrix' });
    expect(screen.getAllByText('probe no item')).toHaveLength(3);
    const title = seen.at(-1)?.title;
    expect([title?.kind, title?.catalogueId, title?.itemId, title?.name, title?.availability?.standard.state]).toEqual(['movie', 'tmdb:603', undefined, 'The Matrix', 'none']);
    expect(screen.getByRole('link', { name: 'Back' }).getAttribute('href')).toBe('/discover');
    expect(screen.getByRole('region', { name: 'Trailers' })).toBeDefined();
    expect(within(screen.getByRole('list', { name: 'Cast' })).getByRole('link', { name: 'Keanu Reeves Neo' })).toBeDefined();
  });

  it('lists the seasons of a show from the title endpoint', async () => {
    const showDetails = details({ kind: 'show', catalogueId: 'tmdb:603', title: 'The Show' });
    const season = (number: number, name: string | null, episodeCount: number, airDate: string | null) =>
      ({ number, name, episodeCount, airDate, standard: 'none', uhd: 'none' });
    show({
      kind: 'show',
      handler: (call) => {
        if (call.path === '/api/v1/discover/show/tmdb%3A603/details') return json(showDetails);
        if (call.path === '/api/v1/discover/show/tmdb%3A603') {
          return json({
            kind: 'show', catalogueId: 'tmdb:603', title: 'The Show', year: 2011, overview: null, posterUrl: null, itemId: null, watchlist: false,
            availability: { standard: { state: 'none' }, uhd: { state: 'none' } },
            seasons: [season(0, 'Specials', 2, null), season(1, null, 10, '2011-04-17')],
            rights: { canRequest: true, canRequest4K: false, movieQuotaRemaining: null, showQuotaRemaining: null, hasDefaultTarget: true, hasDefault4KTarget: false },
          });
        }
        return undefined;
      },
    });
    const seasons = await screen.findByRole('region', { name: 'Seasons' });
    await waitFor(() => {
      expect([...seasons.querySelectorAll('li')].map((li) => li.textContent)).toEqual(['Specials2 episodes', 'Season 110 episodes · 2011']);
    });
  });

  it('falls back to the age level without a certification and leaves out missing facts', async () => {
    show({ body: details({ contentRating: null, ageRating: 12, rating: null, runtimeMinutes: null, genres: [], itemId: null, voteCount: 1 }) });
    await screen.findByRole('heading', { level: 2, name: 'The Matrix' });
    expect(fact('Age rating')).toBe('12+');
    expect(screen.queryByText('TMDB rating')).toBeNull();
    expect(screen.queryByText('Runtime')).toBeNull();
    expect(screen.queryByText('Genres')).toBeNull();
    expect(screen.queryByRole('link', { name: 'View on the shelf' })).toBeNull();
  });

  it('links the cast and the crew to the person page', async () => {
    show();
    const cast = await screen.findByRole('list', { name: 'Cast' });
    expect(within(cast).getByRole('link', { name: 'Keanu Reeves Neo' }).getAttribute('href')).toBe('/person/p-keanu');
    const crew = screen.getByRole('list', { name: 'Crew' });
    expect(within(crew).getByRole('link', { name: 'Lana Wachowski' }).getAttribute('href')).toBe('/person/p-lana');
    expect([...crew.querySelectorAll('li')].map((li) => li.textContent)).toEqual(['Lana Wachowski (Director, Writer)', 'Joel Silver (Producer)']);
  });

  it('offers the request button with the Requests menu', async () => {
    show();
    const button = await screen.findByRole('button', { name: 'Request The Matrix' });
    expect(button.className).toBe('request-button');
    fireEvent.click(button);
    const menu = document.getElementById(button.getAttribute('aria-controls') ?? '');
    expect(menu?.hidden).toBe(false);
    expect(within(menu as HTMLElement).getByRole('button', { name: 'Custom' })).toBeDefined();
  });

  it('puts the title on the to-watch shelf as a wish', async () => {
    const harness = show({ handler: (call) => (call.method === 'PUT' ? json({}) : undefined) });
    const toggle = await screen.findByRole('button', { name: 'To-watch shelf' });
    expect(toggle.getAttribute('aria-pressed')).toBe('false');
    expect(iconOf(toggle)).toEqual(['', 'To-watch shelf', iconPaths.bookmark]);
    fireEvent.click(toggle);
    await waitFor(() => {
      expect(writes(harness.calls)).toEqual([{ method: 'PUT', path: '/api/v1/discover/watchlist', body: { kind: 'movie', catalogueId: 'tmdb:603' } }]);
    });
  });

  it('loads nothing from YouTube before the click, then embeds the nocookie player with a referrer', async () => {
    show();
    const play = await screen.findByRole('button', { name: 'Play Official Trailer (Trailer)' });
    expect(screen.getByRole('button', { name: 'Play Trailer (Teaser)' })).toBeDefined();
    expect(document.querySelector('iframe')).toBeNull();
    expect([...document.querySelectorAll('[src]')].filter((el) => (el.getAttribute('src') ?? '').includes('youtube'))).toEqual([]);
    expect(play.querySelector('img')?.getAttribute('src')).toBe('/base/api/v1/images/tmdb/w300/b1.jpg?st=1');

    fireEvent.click(play);
    const frame = screen.getByTitle<HTMLIFrameElement>('Trailer: Official Trailer');
    expect(frame.tagName).toBe('IFRAME');
    expect(frame.getAttribute('src')).toBe('https://www.youtube-nocookie.com/embed/vKQi3bBA1y8?autoplay=1&rel=0');
    expect(frame.getAttribute('referrerpolicy')).toBe('strict-origin-when-cross-origin');
    expect(frame.getAttribute('allow')).toBe('autoplay; encrypted-media; picture-in-picture; fullscreen');
    expect(frame.hasAttribute('allowfullscreen')).toBe(true);
    expect(document.querySelectorAll('iframe')).toHaveLength(1);
  });

  it('links to YouTube in a new tab while embedding is off', async () => {
    show({ embed: false });
    const link = await screen.findByRole('link', { name: 'Watch Official Trailer (Trailer) on YouTube' });
    expect(link.getAttribute('href')).toBe('https://www.youtube.com/watch?v=vKQi3bBA1y8');
    expect(link.getAttribute('target')).toBe('_blank');
    expect(link.getAttribute('rel')).toBe('noopener noreferrer');
    expect(screen.queryByRole('button', { name: 'Play Official Trailer (Trailer)' })).toBeNull();
  });

  it('switches to the YouTube link once the CSP blocks a frame, not on other violations', async () => {
    show();
    fireEvent.click(await screen.findByRole('button', { name: 'Play Official Trailer (Trailer)' }));
    violation('img-src');
    expect(screen.getByTitle('Trailer: Official Trailer').tagName).toBe('IFRAME');

    violation('frame-src');
    expect(document.querySelector('iframe')).toBeNull();
    expect(screen.getByRole('link', { name: 'Watch Official Trailer (Trailer) on YouTube' }).getAttribute('href')).toBe('https://www.youtube.com/watch?v=vKQi3bBA1y8');
    expect(screen.getByRole('link', { name: 'Watch Trailer (Teaser) on YouTube' }).getAttribute('href')).toBe('https://www.youtube.com/watch?v=m8e-FF8MsqU');
  });

  it('opens the gallery image in a dialog, steps with buttons and arrow keys, and Escape returns the focus', async () => {
    show();
    const thumb = await screen.findByRole('button', { name: 'Open image 2 of 3' });
    thumb.focus();
    fireEvent.click(thumb);

    const dialog = screen.getByRole('dialog', { name: 'Images of The Matrix' });
    const shown = () => within(dialog).getByRole('img');
    expect(shown().getAttribute('alt')).toBe('Image 2 of 3 of The Matrix');
    expect(shown().getAttribute('src')).toBe('/base/api/v1/images/tmdb/w1280/b2.jpg?st=2');
    expect(within(dialog).getByRole('status').textContent).toBe('Image 2 of 3');
    expect(iconOf(within(dialog).getByRole('button', { name: 'Close' }))).toEqual(['', 'Close', iconPaths.cross]);
    expect(iconOf(within(dialog).getByRole('button', { name: 'Previous image' }))).toEqual(['', 'Previous image', iconPaths.previous]);
    expect(iconOf(within(dialog).getByRole('button', { name: 'Next image' }))).toEqual(['', 'Next image', iconPaths.next]);

    fireEvent.click(within(dialog).getByRole('button', { name: 'Next image' }));
    expect(within(dialog).getByRole('status').textContent).toBe('Image 3 of 3');
    expect(shown().getAttribute('src')).toBe('/base/api/v1/images/tmdb/w780/p1.jpg?st=3');

    fireEvent.keyDown(dialog, { key: 'ArrowRight' });
    expect(within(dialog).getByRole('status').textContent).toBe('Image 1 of 3');
    fireEvent.keyDown(dialog, { key: 'ArrowLeft' });
    expect(within(dialog).getByRole('status').textContent).toBe('Image 3 of 3');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Previous image' }));
    expect(within(dialog).getByRole('status').textContent).toBe('Image 2 of 3');

    fireEvent.keyDown(dialog, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(thumb);
  });

  it('keeps the page heading when TMDB does not know the title', async () => {
    show({ handler: (call) => (call.path === detailsPath ? problem(404, 'discover.not_found') : undefined) });
    expect(await screen.findByRole('heading', { level: 2, name: 'Title not found' })).toBeDefined();
    expect(screen.getByRole('alert').textContent).toBe('TMDB does not know this title.');
    expect(screen.getByRole('link', { name: 'Back' }).getAttribute('href')).toBe('/discover');
  });

  it('keeps the page heading while TMDB cannot be reached', async () => {
    show({ handler: (call) => (call.path === detailsPath ? problem(503, 'metadata.provider_unavailable') : undefined) });
    expect(await screen.findByRole('heading', { level: 2, name: 'This title cannot be loaded right now' })).toBeDefined();
    expect(screen.getByRole('alert').textContent).toBe('A metadata provider cannot be reached.');
  });

  it('treats an unknown kind as not found without asking the server', async () => {
    const harness = show({ kind: 'book' });
    expect(await screen.findByRole('heading', { level: 2, name: 'Title not found' })).toBeDefined();
    expect(harness.calls.some((c) => c.path.includes('/discover/'))).toBe(false);
  });
});

describe('Trailer carousel (feedback H)', () => {
  const slideWidth = 800;

  /** jsdom has no layout: every element is one slide wide, `scrollTo` moves `scrollLeft` and reports `scroll`. */
  function fakeLayout() {
    vi.spyOn(HTMLElement.prototype, 'clientWidth', 'get').mockImplementation(() => slideWidth);
    const scrollTo = vi.fn(function (this: HTMLElement, options: ScrollToOptions) {
      this.scrollLeft = options.left ?? 0;
      this.dispatchEvent(new Event('scroll'));
    });
    Object.defineProperty(HTMLElement.prototype, 'scrollTo', { configurable: true, value: scrollTo });
    return scrollTo;
  }

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    Reflect.deleteProperty(HTMLElement.prototype, 'scrollTo');
  });

  const position = () => document.querySelector('.trailer-position')?.textContent;
  const slideOf = (element: HTMLElement) => element.closest('.trailer-slide');
  const currentSlides = () => [...document.querySelectorAll('.trailer-slide.is-current')].map((s) => s.getAttribute('aria-label'));

  it('shows one trailer at a time and pages with previous and next, disabled at the ends', async () => {
    const scrollTo = fakeLayout();
    show();
    const next = await screen.findByRole('button', { name: 'Next trailer' });
    const previous = screen.getByRole('button', { name: 'Previous trailer' });
    const section = screen.getByRole('region', { name: 'Trailers' });
    expect(section.getAttribute('aria-roledescription')).toBe('carousel');
    expect(position()).toBe('1 of 2');
    expect(currentSlides()).toEqual(['1 of 2']);
    expect(slideOf(screen.getByRole('button', { name: 'Play Official Trailer (Trailer)' }))?.getAttribute('aria-roledescription')).toBe('trailer');
    expect([previous.hasAttribute('disabled'), next.hasAttribute('disabled')]).toEqual([true, false]);
    expect(iconOf(next)).toEqual(['', 'Next trailer', iconPaths.next]);
    expect(iconOf(previous)).toEqual(['', 'Previous trailer', iconPaths.previous]);

    fireEvent.click(next);
    expect(scrollTo).toHaveBeenLastCalledWith({ left: slideWidth, behavior: 'smooth' });
    expect(position()).toBe('2 of 2');
    expect(currentSlides()).toEqual(['2 of 2']);
    expect([previous.hasAttribute('disabled'), next.hasAttribute('disabled')]).toEqual([false, true]);

    fireEvent.click(previous);
    expect(scrollTo).toHaveBeenLastCalledWith({ left: 0, behavior: 'smooth' });
    expect(position()).toBe('1 of 2');
  });

  it('follows a swipe or keyboard scroll of the track', async () => {
    fakeLayout();
    show();
    const next = await screen.findByRole('button', { name: 'Next trailer' });
    const track = document.getElementById(next.getAttribute('aria-controls') ?? '') as HTMLElement;
    track.scrollLeft = slideWidth;
    fireEvent.scroll(track);
    expect(position()).toBe('2 of 2');
    expect(next.hasAttribute('disabled')).toBe(true);
  });

  it('shows neither buttons nor a position for a single trailer', async () => {
    show({ body: details({ trailers: [{ key: 'vKQi3bBA1y8', name: 'Official Trailer', type: 'Trailer', language: 'en' }] }) });
    const play = await screen.findByRole('button', { name: 'Play Official Trailer (Trailer)' });
    expect(screen.queryByRole('button', { name: 'Next trailer' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Previous trailer' })).toBeNull();
    expect(document.querySelector('.trailer-position')).toBeNull();
    expect(screen.getByRole('region', { name: 'Trailers' }).hasAttribute('aria-roledescription')).toBe(false);
    expect(slideOf(play)?.hasAttribute('role')).toBe(false);
  });

  it('drops the player of a trailer that is no longer current', async () => {
    fakeLayout();
    show();
    fireEvent.click(await screen.findByRole('button', { name: 'Play Official Trailer (Trailer)' }));
    expect(screen.getByTitle('Trailer: Official Trailer').tagName).toBe('IFRAME');

    fireEvent.click(screen.getByRole('button', { name: 'Next trailer' }));
    expect(document.querySelector('iframe')).toBeNull();
    expect(screen.getByRole('button', { name: 'Play Official Trailer (Trailer)' })).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Previous trailer' }));
    expect(document.querySelector('iframe')).toBeNull();
  });

  it('keeps every trailer a YouTube link in link-only mode', async () => {
    fakeLayout();
    show({ embed: false });
    await screen.findByRole('link', { name: 'Watch Official Trailer (Trailer) on YouTube' });
    fireEvent.click(screen.getByRole('button', { name: 'Next trailer' }));
    expect(position()).toBe('2 of 2');
    expect(screen.getByRole('link', { name: 'Watch Trailer (Teaser) on YouTube' }).getAttribute('href')).toBe('https://www.youtube.com/watch?v=m8e-FF8MsqU');
    expect(screen.queryByRole('button', { name: /^Play / })).toBeNull();
    expect(document.querySelector('iframe')).toBeNull();
  });

  it('never changes the trailer by itself', async () => {
    fakeLayout();
    show();
    await screen.findByRole('button', { name: 'Next trailer' });
    vi.useFakeTimers();
    act(() => {
      vi.advanceTimersByTime(60_000);
    });
    expect(position()).toBe('1 of 2');
    expect(currentSlides()).toEqual(['1 of 2']);
  });
});
