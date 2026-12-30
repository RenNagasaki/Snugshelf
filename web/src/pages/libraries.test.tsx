import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { arrInstancesKey } from '../integrations/arrInstances';
import { iconPaths } from '../ui/icons';
import type { LibraryView } from '../ui/libraries';
import { AdminLibrariesPage } from './libraries';
import { allMetadataProviders, allLibraryTypes, withLibraryTypes } from '../ui/testLibraryTypes';
import type { MetadataProviderView } from '../metadata/providers';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function library(over: Partial<LibraryView>): LibraryView {
  return {
    id: 'lib-m',
    name: 'Movies',
    type: 'movies',
    ratingCountry: 'US',
    scanSchedule: null,
    arrKind: null,
    historyBaselineAt: null,
    folders: [{ id: 'f1', path: '/media/movies', initialScanCompletedAt: '2026-12-01T00:00:00Z' }],
    deletingAt: null,
    deleteJobId: null,
    settings: {},
    typeAvailable: true,
    ...over,
  };
}

const libraries = [
  library({}),
  library({
    id: 'lib-c',
    name: 'Ads',
    type: 'clips',
    folders: [{ id: 'f2', path: '/media/ads', initialScanCompletedAt: '2026-12-01T00:00:00Z' }],
    settings: { DefaultAgeRating: 12 } as unknown as LibraryView['settings'],
  }),
];

function renderPage(list: readonly LibraryView[] = libraries, posts: unknown[] = [], providers: readonly MetadataProviderView[] = allMetadataProviders, arr: () => Response = () => json([])) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/libraries' && request.method === 'POST') {
      const body = JSON.parse(await request.text()) as Record<string, unknown>;
      posts.push(body);
      return json(library({ id: 'new', name: String(body.name), type: String(body.type) }));
    }
    if (path.startsWith('/api/v1/libraries/lib-') && request.method === 'PUT') {
      const body = JSON.parse(await request.text()) as Record<string, unknown>;
      posts.push(body);
      return json(library({ id: path.slice('/api/v1/libraries/'.length), name: String(body.name), type: String(body.type) }));
    }
    if (path === '/api/v1/libraries') return Promise.resolve(json(list));
    if (path === '/api/v1/libraries/rating-countries') return Promise.resolve(json({ countries: [{ code: 'US' }, { code: 'DE' }] }));
    if (path === '/api/v1/integrations/arr') return Promise.resolve(arr());
    if (path === '/api/v1/users') return Promise.resolve(json([]));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch, allLibraryTypes, providers) }), events };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <AdminLibrariesPage />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return client;
}

/** "Add library" waits for the library types; the form opens once they are there. */
async function openNewLibrary() {
  const add = await screen.findByRole<HTMLButtonElement>('button', { name: 'Add library' });
  await waitFor(() => {
    expect(add.disabled).toBe(false);
  });
  fireEvent.click(add);
}

const optionTexts = (select: HTMLElement) => within(select).getAllByRole('option').map((o) => o.textContent);

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('addon for Sonarr and Radarr off', () => {
  const offText = 'The addon for Sonarr and Radarr is disabled or missing. Until it is active again, their webhooks start no scans.';
  const refused = (code: string, status: number) => () => json({ status, code, title: code }, status);

  it('says so above the unchanged list for addon.not_found, without an error', async () => {
    renderPage(libraries, [], allMetadataProviders, refused('addon.not_found', 404));
    expect((await screen.findByRole('note')).textContent).toBe(offText);
    expect((await screen.findByRole<HTMLButtonElement>('button', { name: 'Edit Movies' })).disabled).toBe(false);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it.each([
    ['with the addon loaded', () => json([]), 'success'],
    ['for another error', refused('server.internal_error', 500), 'error'],
  ])('says nothing %s', async (_, arr, status) => {
    const client = renderPage(libraries, [], allMetadataProviders, arr);
    await screen.findByRole('button', { name: 'Edit Movies' });
    await waitFor(() => {
      expect(client.getQueryState(arrInstancesKey)?.status).toBe(status);
    });
    expect(screen.queryByRole('note')).toBeNull();
  });
});

describe('clips libraries in the admin libraries page', () => {
  it('editing a clips library shows the default age rating and none of the movie or show settings', async () => {
    renderPage();
    expect(look(await screen.findByRole('button', { name: 'Edit Ads' }))).toEqual(['', iconPaths.edit]);
    expect(look(screen.getByRole('button', { name: 'Delete Ads' }))).toEqual(['', iconPaths.trash]);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Ads' }));
    const form = screen.getByRole('form', { name: 'Edit Ads' });
    const age = within(form).getByLabelText<HTMLSelectElement>('Default age rating');
    expect(optionTexts(age)).toEqual(['Not rated', '0 and up', '6 and up', '12 and up', '16 and up', '18 and up']);
    expect(age.value).toBe('12');
    expect(within(form).getByText("Clips without their own rating get this one. Not rated: each user's setting for titles without a rating applies.")).toBeDefined();
    expect(within(form).queryByLabelText('Episode ordering')).toBeNull();
    expect(within(form).queryByLabelText('Numbering of the files (optional)')).toBeNull();
    expect(within(form).queryByLabelText('Metadata language')).toBeNull();
  });

  it('editing a movies library shows no age select', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Movies' }));
    const form = screen.getByRole('form', { name: 'Edit Movies' });
    expect(within(form).queryByLabelText('Default age rating')).toBeNull();
    expect(within(form).getByLabelText('Metadata language')).toBeDefined();
    await within(form).findByLabelText('Age rating country');
    const selects = within(form).getAllByRole<HTMLSelectElement>('combobox');
    expect(selects.map((select) => select.labels[0]?.textContent)).toEqual(['Type', 'Age rating country', 'Metadata language']);
  });

  it('offers "Build previews" only for the movies library', async () => {
    renderPage();
    expect(await screen.findByRole('button', { name: 'Build previews of Movies' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Scan Ads' })).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Build previews of Ads' })).toBeNull();
    expect(screen.getByRole('row', { name: /^Ads/ }).textContent).toContain('Filler');
  });

  it('the type select of a new library offers every type of GET /library-types with its label', async () => {
    renderPage();
    await openNewLibrary();
    const type = screen.getByLabelText<HTMLSelectElement>('Type');
    expect(optionTexts(type)).toEqual(['Movies', 'Shows', 'Filler', 'YouTube', 'Books']);
    expect(type.value).toBe('movies');
    fireEvent.change(type, { target: { value: 'clips' } });
    expect(screen.getByLabelText('Default age rating')).toBeDefined();
  });

  it('a YouTube library asks for no folders, language or scan schedule', async () => {
    renderPage();
    await openNewLibrary();
    const labels = ['Folders', 'Metadata language', 'Scan schedule (cron, optional)'];
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual(labels);
    fireEvent.change(screen.getByLabelText<HTMLSelectElement>('Type'), { target: { value: 'youtube' } });
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual([]);
  });
});

describe('library types of addons in the admin libraries page (m8-ext)', () => {
  it('a books library asks for folders and schedule only and is sent with its type', async () => {
    const posts: unknown[] = [];
    renderPage(libraries, posts);
    await openNewLibrary();
    const form = screen.getByRole('form', { name: 'New library' });
    fireEvent.change(within(form).getByLabelText('Type'), { target: { value: 'books' } });
    const asked = ['Folders', 'Scan schedule (cron, optional)', 'Metadata language', 'Episode ordering', 'Numbering of the files (optional)', 'Default age rating', 'Anime library'];
    expect(asked.filter((label) => within(form).queryByLabelText(label) !== null)).toEqual(['Folders', 'Scan schedule (cron, optional)', 'Episode ordering']);
    const providers = within(form).getByRole('group', { name: 'Metadata providers' });
    expect(within(providers).getAllByRole('checkbox').map((c) => [c.parentElement?.textContent, (c as HTMLInputElement).checked])).toEqual([['BookDB', true]]);
    expect(optionTexts(within(form).getByLabelText('Episode ordering'))).toEqual(['Default (BookDB, by volume)', 'As numbered in the files', 'BookDB, by volume']);
    fireEvent.change(within(form).getByLabelText('Name'), { target: { value: 'Comics' } });
    fireEvent.change(within(form).getByLabelText('Folders'), { target: { value: '/media/comics' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Save library' }));
    await waitFor(() => {
      expect(posts).toEqual([{ name: 'Comics', type: 'books', folders: ['/media/comics'], ratingCountry: null, scanSchedule: null, settings: null }]);
    });
  });

  it('marks a library whose type is unavailable and disables what the API refuses', async () => {
    const gone = library({ id: 'lib-g', name: 'Comics', type: 'comics', typeAvailable: false, folders: [{ id: 'f3', path: '/media/comics', initialScanCompletedAt: null }] });
    renderPage([library({}), gone]);
    const row = await screen.findByRole('row', { name: /^Comics/ });
    const marker = within(row).getByText('Addon disabled');
    expect(marker.getAttribute('title')).toBe('The addon of this library type is disabled or missing. The library stays, is hidden from users and cannot be changed or scanned until the addon is back.');
    expect(within(row).getAllByRole('cell')[0]?.textContent).toBe('comics Addon disabled');
    const disabled = (name: string) => within(row).getByRole<HTMLButtonElement>('button', { name }).disabled;
    expect([disabled('Edit Comics'), disabled('Scan Comics'), disabled('Refresh metadata of Comics'), disabled('Delete Comics')]).toEqual([true, true, true, false]);
    expect(within(row).queryByRole('button', { name: 'Build previews of Comics' })).toBeNull();
    const movies = screen.getByRole('row', { name: /^Movies/ });
    expect(within(movies).queryByText('Addon disabled')).toBeNull();
    expect(within(movies).getByRole<HTMLButtonElement>('button', { name: 'Scan Movies' }).disabled).toBe(false);
  });
});

const shows = library({
  id: 'lib-s',
  name: 'Shows',
  type: 'shows',
  folders: [{ id: 'f4', path: '/media/shows', initialScanCompletedAt: '2026-12-01T00:00:00Z' }],
});

const tvdb: MetadataProviderView = {
  id: 'org.example.tvdb',
  addonId: 'org.example.tvdb',
  label: 'TheTVDB',
  kinds: ['show', 'season', 'episode'],
  identityKeys: ['tvdb'],
  search: true,
  orderings: [{ value: 'org.example.tvdb.dvd', label: 'TheTVDB, DVD order' }],
  imageSizes: [],
  active: false,
};

/** Provider rows of the open form: label (with its marker) and tick, in the shown order. */
const providerRows = (form: HTMLElement) =>
  within(within(form).getByRole('list', { name: 'Order of the metadata providers' }))
    .getAllByRole('listitem')
    .map((li) => [within(li).getByRole<HTMLInputElement>('checkbox').parentElement?.textContent, li.querySelector('.tag')?.textContent ?? null, within(li).getByRole<HTMLInputElement>('checkbox').checked]);

async function editShows(list: readonly LibraryView[], providers: readonly MetadataProviderView[] = [...allMetadataProviders, tvdb]) {
  const posts: unknown[] = [];
  renderPage(list, posts, providers);
  fireEvent.click(await screen.findByRole('button', { name: `Edit ${list[0]?.name ?? ''}` }));
  const form = screen.getByRole('form', { name: `Edit ${list[0]?.name ?? ''}` });
  await within(form).findByRole('group', { name: 'Metadata providers' });
  return { form, posts };
}

const save = async (form: HTMLElement, posts: unknown[]) => {
  fireEvent.click(within(form).getByRole('button', { name: 'Save library' }));
  await waitFor(() => {
    expect(posts).toHaveLength(1);
  });
  return (posts[0] as { settings: unknown }).settings;
};

describe('metadata providers of a library (decision 4, 8)', () => {
  it('shows the type default ticked in order, other serving providers unticked and inactive ones marked', async () => {
    const { form } = await editShows([shows]);
    expect(providerRows(form)).toEqual([
      ['NFO files', null, true],
      ['TMDB', null, true],
      ['TheTVDB', 'inactive', false],
    ]);
    expect(within(form).getByText('The default of the library type applies.')).toBeDefined();
    const marker = within(form).getByText('inactive');
    expect(marker.getAttribute('title')).toBe('This provider is not active right now (for example without its API key or with its addon disabled). It is skipped until it is active again.');
  });

  it('moving a provider stores the list in the new order and moves the focus with it', async () => {
    const { form, posts } = await editShows([shows]);
    const up = within(form).getByRole<HTMLButtonElement>('button', { name: 'Move TMDB up' });
    expect([look(up), within(form).getByRole<HTMLButtonElement>('button', { name: 'Move NFO files up' }).disabled]).toEqual([['', iconPaths.up], true]);
    fireEvent.click(up);
    expect(providerRows(form).map(([label]) => label)).toEqual(['TMDB', 'NFO files', 'TheTVDB']);
    expect(screen.getByRole('status').textContent).toBe('TMDB: position 1 of 2');
    expect(document.activeElement).toBe(within(form).getByRole('button', { name: 'Move TMDB down' }));
    expect(await save(form, posts)).toEqual({ MetadataProviders: ['tmdb', 'nfo'] });
  });

  it('ticking adds at the end, unticking removes; the orderings follow the edited list', async () => {
    const { form, posts } = await editShows([shows]);
    fireEvent.click(within(form).getByRole('checkbox', { name: 'TheTVDB' }));
    fireEvent.click(within(form).getByRole('checkbox', { name: 'TMDB' }));
    expect(providerRows(form)).toEqual([
      ['NFO files', null, true],
      ['TheTVDB', 'inactive', true],
      ['TMDB', null, false],
    ]);
    const ordering = within(form).getByLabelText<HTMLSelectElement>('Episode ordering');
    expect(optionTexts(ordering)).toEqual(['Default (TheTVDB, DVD order)', 'As numbered in the files', 'TheTVDB, DVD order (provider inactive)']);
    expect(within(ordering).getAllByRole<HTMLOptionElement>('option').map((o) => o.disabled)).toEqual([false, false, true]);
    expect(await save(form, posts)).toEqual({ MetadataProviders: ['nfo', 'org.example.tvdb'] });
  });

  it('reset to default removes the stored list', async () => {
    const stored = library({ ...shows, settings: { MetadataProviders: ['tmdb'], EpisodeOrdering: 'tmdb.aired' } as unknown as LibraryView['settings'] });
    const { form, posts } = await editShows([stored]);
    expect(providerRows(form)).toEqual([
      ['TMDB', null, true],
      ['NFO files', null, false],
      ['TheTVDB', 'inactive', false],
    ]);
    expect(within(form).getByLabelText<HTMLSelectElement>('Episode ordering').value).toBe('tmdb.aired');
    fireEvent.click(within(form).getByRole('button', { name: 'Reset to default' }));
    expect(providerRows(form).map(([, , ticked]) => ticked)).toEqual([true, true, false]);
    expect(screen.getByRole('status').textContent).toBe('The default of the library type applies again.');
    expect(await save(form, posts)).toEqual({ EpisodeOrdering: 'tmdb.aired' });
  });

  it('a stored id without a provider stays marked until the list changes, then drops out', async () => {
    const stored = library({ ...shows, settings: { MetadataProviders: ['gone.provider', 'tmdb'] } as unknown as LibraryView['settings'] });
    const { form, posts } = await editShows([stored]);
    expect(providerRows(form)).toEqual([
      ['gone.provider', 'not installed', true],
      ['TMDB', null, true],
      ['NFO files', null, false],
      ['TheTVDB', 'inactive', false],
    ]);
    fireEvent.click(within(form).getByRole('checkbox', { name: 'NFO files' }));
    expect(providerRows(form).map(([label]) => label)).toEqual(['TMDB', 'NFO files', 'TheTVDB']);
    expect(await save(form, posts)).toEqual({ MetadataProviders: ['tmdb', 'nfo'] });
  });

  it('a stored ordering no provider of the list reports stays selectable, marked', async () => {
    const stored = library({ ...shows, settings: { EpisodeOrdering: 'org.example.gone.aired' } as unknown as LibraryView['settings'] });
    const { form } = await editShows([stored], allMetadataProviders);
    const ordering = within(form).getByLabelText<HTMLSelectElement>('Episode ordering');
    expect(optionTexts(ordering)).toEqual(['Default (TMDB, aired order)', 'As numbered in the files', 'TMDB, aired order', 'org.example.gone.aired (not available)']);
    expect(ordering.value).toBe('org.example.gone.aired');
  });

  it('without a provider serving the type there is no provider list', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Ads' }));
    const form = screen.getByRole('form', { name: 'Edit Ads' });
    await within(form).findByLabelText('Age rating country');
    expect(within(form).queryByRole('group', { name: 'Metadata providers' })).toBeNull();
  });
});
