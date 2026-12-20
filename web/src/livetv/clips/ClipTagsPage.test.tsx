import { QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { ServicesProvider } from '../../app/context';
import { initI18n } from '../../i18n';
import { noSlots } from '../../item/slots';
import * as liveTv from '../../routes/livetv';
import { rootRoute } from '../../routes/root';
import type { LibraryView } from '../../ui/libraries';
import type { ClipPage, ClipTagCount, ClipView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, fakeServices, json, problem, route, testQueryClient, type Call, type Handler } from '../testHarness';
import { titleFilterDelayMs } from './clipTags';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

const library = (id: string, name: string, type: string): LibraryView => ({
  id,
  name,
  type,
  ratingCountry: 'US',
  scanSchedule: null,
  arrKind: null,
  historyBaselineAt: null,
  folders: [],
  deletingAt: null,
  deleteJobId: null,
  settings: {},
  typeAvailable: true,
});

const clip = (id: string, title: string, tags: ClipView['tags'], over: Partial<ClipView> = {}): ClipView => ({
  id,
  libraryId: 'lib-1',
  title,
  runtimeMs: 95_000,
  contentRating: null,
  ageRating: null,
  effectiveAgeRating: '12',
  tags,
  addedAt: '2026-12-01T10:00:00Z',
  ...over,
});

const counts: ClipTagCount[] = [
  { tag: 'bumper', count: 4 },
  { tag: 'night', count: '2' },
];

interface Setup {
  readonly path?: string;
  readonly clips?: (call: Call) => Response;
  readonly put?: (call: Call) => Response;
}

/** Router over the Live TV routes at `path` with a fake server: clips of `state.clips`, a PUT stores the manual tags. */
function renderClips({ path = '/livetv/clips', clips, put }: Setup = {}) {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  const state: { clips: ClipView[] } = {
    clips: [clip('c1', 'Clip A', [{ tag: 'bumper', source: 'folder' }, { tag: 'night', source: 'manual' }]), clip('c2', 'Clip B', [])],
  };
  const handler: Handler = (call) => {
    if (route(call, 'GET', '/api/v1/libraries')) return json([library('lib-1', 'Bumpers', 'clips'), library('lib-m', 'Movies', 'movies')]);
    if (route(call, 'GET', '/api/v1/clips/tags')) return json(counts);
    if (route(call, 'GET', '/api/v1/clips')) return clips?.(call) ?? json({ items: state.clips, nextCursor: null } satisfies ClipPage);
    const match = /^\/api\/v1\/clips\/(.+)\/tags$/u.exec(call.path);
    if (call.method === 'PUT' && match !== null) {
      if (put !== undefined) return put(call);
      const manual = (call.body as string[]).map((tag) => ({ tag, source: 'manual' as const }));
      state.clips = state.clips.map((c) => (c.id === match[1] ? { ...c, tags: [...c.tags.filter((t) => t.source === 'folder'), ...manual] } : c));
      return json(['response-only']);
    }
    return undefined;
  };
  const fake = fakeServices(handler);
  const queryClient = testQueryClient();
  const router = createRouter({
    routeTree: rootRoute.addChildren([...liveTv.routes]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav: liveTv.nav, slots: noSlots, queryClient, services: fake.services },
  });
  render(
    <ServicesProvider services={fake.services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { ...fake, router, state };
}

const clipCalls = (calls: readonly Call[]) => calls.filter((c) => route(c, 'GET', '/api/v1/clips'));
const query = (call: Call | undefined) => Object.fromEntries(call?.query ?? []);
const puts = (calls: readonly Call[]) => calls.filter((c) => c.method === 'PUT');
const tagsOf = (title: string) =>
  within(screen.getByRole('list', { name: `Tags of ${title}` }))
    .getAllByRole('listitem')
    .map((li) => li.firstChild?.textContent);
const addTag = (title: string, value: string) => {
  fireEvent.change(screen.getByLabelText(`New tag for ${title}`), { target: { value } });
  fireEvent.click(screen.getByRole('button', { name: `Add tag to ${title}` }));
};

describe('Clip tags /livetv/clips', () => {
  it('sends the filters of the search params and follows filter changes', async () => {
    const { calls, router } = renderClips({ path: '/livetv/clips?libraryId=lib-1&tag=bumper&q=intro' });
    await screen.findByRole('heading', { name: 'Clip A' });
    expect(query(clipCalls(calls)[0])).toEqual({ libraryId: 'lib-1', tag: 'bumper', q: 'intro' });
    expect(calls.filter((c) => route(c, 'GET', '/api/v1/clips/tags')).map((c) => c.query.get('libraryId'))).toEqual(['lib-1']);
    expect(within(screen.getByLabelText('Library')).getAllByRole('option').map((o) => o.textContent)).toEqual(['All libraries', 'Bumpers']);
    await screen.findByRole('option', { name: 'night (2)' });

    fireEvent.change(screen.getByLabelText('Tag'), { target: { value: 'night' } });
    await waitFor(() => {
      expect(query(clipCalls(calls).at(-1))).toEqual({ libraryId: 'lib-1', tag: 'night', q: 'intro' });
    });
    fireEvent.change(screen.getByLabelText('Library'), { target: { value: '' } });
    await waitFor(() => {
      expect(query(clipCalls(calls).at(-1))).toEqual({ tag: 'night', q: 'intro' });
    });
    expect(router.state.location.search).toEqual({ tag: 'night', q: 'intro' });
  });

  it('debounces the title filter and caps it at 100 characters', async () => {
    const { calls, router } = renderClips();
    await screen.findByRole('heading', { name: 'Clip A' });
    const input = screen.getByLabelText<HTMLInputElement>('Title contains');
    fireEvent.change(input, { target: { value: 'x'.repeat(150) } });
    expect(input.value).toHaveLength(100);
    expect(clipCalls(calls)).toHaveLength(1);
    act(() => {
      vi.advanceTimersByTime(titleFilterDelayMs);
    });
    await waitFor(() => {
      expect(query(clipCalls(calls).at(-1))).toEqual({ q: 'x'.repeat(100) });
    });
    expect(router.state.location.search).toEqual({ q: 'x'.repeat(100) });

    fireEvent.change(input, { target: { value: '   ' } });
    act(() => {
      vi.advanceTimersByTime(titleFilterDelayMs);
    });
    await waitFor(() => {
      expect(router.state.location.search).toEqual({});
    });
    expect(clipCalls(calls).map((c) => c.query.has('q'))).toEqual([false, true]);
  });

  it('caps an over-long q of the URL', async () => {
    const { calls } = renderClips({ path: `/livetv/clips?q=${'y'.repeat(150)}` });
    await screen.findByRole('heading', { name: 'Clip A' });
    expect(clipCalls(calls)[0]?.query.get('q')).toBe('y'.repeat(100));
  });

  it('loads more with the cursor and appends the page', async () => {
    const { calls } = renderClips({
      path: '/livetv/clips?tag=bumper',
      clips: (call) =>
        call.query.get('cursor') === 'next-1'
          ? json({ items: [clip('c3', 'Clip C', [])], nextCursor: null })
          : json({ items: [clip('c1', 'Clip A', [])], nextCursor: 'next-1' }),
    });
    const more = await screen.findByRole('button', { name: 'Load more clips' });
    expect(iconShape(more)).toEqual({ text: '', d: iconPaths.chevronDown });
    fireEvent.click(more);
    await screen.findByRole('heading', { name: 'Clip C' });
    expect(clipCalls(calls).map(query)).toEqual([{ tag: 'bumper' }, { tag: 'bumper', cursor: 'next-1' }]);
    expect(screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual(['Clip A', 'Clip C']);
    expect(screen.queryByRole('button', { name: 'Load more clips' })).toBeNull();
  });

  it('shows runtime, age rating and folder tags without a remove button', async () => {
    renderClips();
    await screen.findByRole('heading', { name: 'Clip A' });
    expect(tagsOf('Clip A')).toEqual(['bumper', 'night']);
    expect(within(screen.getByRole('list', { name: 'Tags of Clip A' })).getByText('from folder')).toBeDefined();
    expect(iconShape(screen.getByRole('button', { name: 'Remove night from Clip A' }))).toEqual({ text: '', d: iconPaths.cross });
    expect(screen.queryByRole('button', { name: 'Remove bumper from Clip A' })).toBeNull();
    expect(screen.getAllByText('1:35 \u00b7 12+')).toHaveLength(2);
  });

  it('adds the normalized tag among the manual tags and shows the tags of the refetched list', async () => {
    const { calls } = renderClips();
    await screen.findByRole('heading', { name: 'Clip A' });
    const tagCountCalls = () => calls.filter((c) => route(c, 'GET', '/api/v1/clips/tags')).length;
    const before = { clips: clipCalls(calls).length, counts: tagCountCalls() };
    addTag('Clip A', '  Intro  Night ');
    await waitFor(() => {
      expect(tagsOf('Clip A')).toEqual(['bumper', 'night', 'intro night']);
    });
    expect(puts(calls).map((c) => [c.path, c.body])).toEqual([['/api/v1/clips/c1/tags', ['night', 'intro night']]]);
    expect(clipCalls(calls).length).toBe(before.clips + 1);
    expect(tagCountCalls()).toBe(before.counts + 1);
    expect(screen.queryByText('response-only')).toBeNull();
    expect(screen.getByLabelText<HTMLInputElement>('New tag for Clip A').value).toBe('');
  });

  it('removes a manual tag with the remaining manual tags only', async () => {
    const { calls } = renderClips();
    fireEvent.click(await screen.findByRole('button', { name: 'Remove night from Clip A' }));
    await waitFor(() => {
      expect(tagsOf('Clip A')).toEqual(['bumper']);
    });
    expect(puts(calls).map((c) => c.body)).toEqual([[]]);
  });

  it('sends nothing for a tag equal to a folder tag', async () => {
    const { calls } = renderClips();
    await screen.findByRole('heading', { name: 'Clip A' });
    addTag('Clip A', ' BUMPER ');
    await screen.findByText('bumper is already there.');
    expect(puts(calls)).toHaveLength(0);
  });

  it('refuses a tag longer than 100 after normalizing and a 101st tag before the request', async () => {
    const full = Array.from({ length: 100 }, (_, i) => ({ tag: `t${String(i)}`, source: 'manual' as const }));
    const { calls } = renderClips({ clips: () => json({ items: [clip('c1', 'Clip A', full), clip('c2', 'Clip B', [])], nextCursor: null }) });
    await screen.findByRole('heading', { name: 'Clip A' });
    addTag('Clip B', `${'a'.repeat(60)}   ${'b'.repeat(40)}`);
    const tooLong = await screen.findByText('A tag has at most 100 characters.');
    expect(screen.getByLabelText('New tag for Clip B').getAttribute('aria-describedby')).toBe(tooLong.id);
    addTag('Clip A', 'one more');
    await screen.findByText('A clip has at most 100 tags of its own.');
    expect(puts(calls)).toHaveLength(0);

    addTag('Clip B', `${'a'.repeat(60)}   ${'b'.repeat(39)}`);
    await waitFor(() => {
      expect(puts(calls).map((c) => c.body)).toEqual([[`${'a'.repeat(60)} ${'b'.repeat(39)}`]]);
    });
  });

  it('shows the PUT error at the clip', async () => {
    renderClips({ put: () => problem('item.not_found', 404) });
    await screen.findByRole('heading', { name: 'Clip A' });
    addTag('Clip B', 'intro');
    expect((await screen.findByRole('alert')).closest('li')?.querySelector('h3')?.textContent).toBe('Clip B');
  });

  it('shows the 403 text instead of the list', async () => {
    renderClips({ clips: () => problem('channel.create_forbidden', 403) });
    expect((await screen.findByRole('alert')).textContent).toBe('You may not create channels. An admin can allow it.');
    expect(screen.queryByRole('list', { name: 'Clips' })).toBeNull();
    expect(screen.queryByLabelText('Title contains')).toBeNull();
  });
});
