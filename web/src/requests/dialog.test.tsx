import { cleanup, fireEvent, screen, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { DiscoverSeasonView, QualityState, RequestTargetOptions } from './model';
import { RequestDialog } from './RequestDialog';
import { problem, renderWith, rights, titlePath, titleView, writes } from './testHarness';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});


function season(number: number, standard: QualityState, uhd: QualityState = 'none'): DiscoverSeasonView {
  return { number, name: null, episodeCount: number === 0 ? 1 : 8, airDate: null, standard, uhd };
}

interface Submitted {
  readonly body: unknown;
  readonly quality: string;
}

function dialog(props: { kind?: 'movie' | 'show'; catalogueId?: string; preferred?: 'standard' | 'uhd'; submitted?: Submitted[]; closed?: { count: number } } = {}) {
  return function Page() {
    return (
      <RequestDialog
        kind={props.kind ?? 'movie'}
        catalogueId={props.catalogueId ?? 'tmdb:603'}
        title={props.kind === 'show' ? 'Game of Thrones' : 'The Matrix'}
        {...(props.preferred === undefined ? {} : { preferred: props.preferred })}
        onSubmit={(body, quality) => {
          props.submitted?.push({ body, quality });
        }}
        onClose={() => {
          if (props.closed !== undefined) props.closed.count += 1;
        }}
      />
    );
  };
}

/** The dialog once the title detail has loaded (the form has its own Cancel button). */
async function loaded(name: string): Promise<HTMLElement> {
  const form = await screen.findByRole('dialog', { name });
  await within(form).findByRole('button', { name: 'Cancel' });
  return form;
}

describe('request dialog', () => {
  it('hands a standard movie request to the button and closes', async () => {
    const submitted: Submitted[] = [];
    const closed = { count: 0 };
    const { calls } = renderWith(dialog({ submitted, closed }), { routes: { [titlePath('movie', 'tmdb:603')]: titleView() } });
    const form = await loaded('Request The Matrix');
    expect(within(form).getByRole<HTMLInputElement>('radio', { name: 'Standard' }).checked).toBe(true);
    expect(within(form).queryByRole('radio', { name: '4K' })).toBeNull();
    expect(within(form).getByText('An admin approves it first.')).toBeDefined();
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect(submitted).toEqual([{ body: { kind: 'movie', catalogueId: 'tmdb:603', is4K: false }, quality: 'standard' }]);
    expect(closed.count).toBe(1);
    expect(writes(calls)).toEqual([]);
  });

  it('offers 4K only with the right and a 4K default, starts at the preferred quality and tells auto-approval', async () => {
    const view = titleView({ availability: { standard: { state: 'available' }, uhd: { state: 'none' } }, rights: rights({ canRequest4K: true, hasDefault4KTarget: true, autoApprove4K: true }) });
    const submitted: Submitted[] = [];
    renderWith(dialog({ preferred: 'uhd', submitted }), { routes: { [titlePath('movie', 'tmdb:603')]: view } });
    const form = await loaded('Request The Matrix');
    const standard = within(form).getByRole<HTMLInputElement>('radio', { name: /^Standard/ });
    expect(standard.disabled).toBe(true);
    expect(standard.closest('label')?.textContent).toBe('Standardalready on the shelf');
    expect(within(form).getByRole<HTMLInputElement>('radio', { name: '4K' }).checked).toBe(true);
    expect(within(form).getByText('It gets added right away.')).toBeDefined();
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect(submitted).toEqual([{ body: { kind: 'movie', catalogueId: 'tmdb:603', is4K: true }, quality: 'uhd' }]);
  });

  it('hides 4K without a 4K default request target', async () => {
    renderWith(dialog({ preferred: 'uhd' }), { routes: { [titlePath('movie', 'tmdb:603')]: titleView({ rights: rights({ canRequest4K: true, hasDefault4KTarget: false }) }) } });
    const form = await loaded('Request The Matrix');
    expect(within(form).getAllByRole('radio').map((r) => r.getAttribute('value'))).toEqual(['standard']);
  });

  it('disables present and requested seasons, preselects all open seasons above 0 and sends the ticked ones', async () => {
    const view = titleView({
      kind: 'show',
      catalogueId: 'tmdb:1399',
      title: 'Game of Thrones',
      seasons: [season(0, 'none'), season(1, 'available'), season(2, 'requested'), season(3, 'none'), season(4, 'partial')],
    });
    const submitted: Submitted[] = [];
    renderWith(dialog({ kind: 'show', catalogueId: 'tmdb:1399', submitted }), { routes: { [titlePath('show', 'tmdb:1399')]: view } });
    const form = await loaded('Request Game of Thrones');
    const box = (name: RegExp) => within(form).getByRole<HTMLInputElement>('checkbox', { name });
    expect([box(/^Season 1/).disabled, box(/^Season 2/).disabled, box(/^Season 3/).disabled, box(/^Season 4/).disabled]).toEqual([true, true, false, false]);
    expect(box(/^Season 1/).closest('label')?.textContent).toBe('Season 18 episodeson your shelf');
    expect(box(/^Season 4/).closest('label')?.textContent).toBe('Season 48 episodespartly on your shelf');
    expect([box(/^Specials/).checked, box(/^Season 3/).checked, box(/^Season 4/).checked, box(/^All seasons/).checked]).toEqual([false, true, true, true]);

    fireEvent.click(box(/^Season 4/));
    expect(box(/^All seasons/).checked).toBe(false);
    fireEvent.click(box(/^Specials/));
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect(submitted).toEqual([{ body: { kind: 'show', catalogueId: 'tmdb:1399', is4K: false, seasons: [0, 3] }, quality: 'standard' }]);
  });

  it('"All seasons" unticks every open season, and no season blocks sending with season_invalid', async () => {
    const view = titleView({ kind: 'show', catalogueId: 'tmdb:1399', seasons: [season(1, 'none'), season(2, 'none')] });
    const submitted: Submitted[] = [];
    const { calls } = renderWith(dialog({ kind: 'show', catalogueId: 'tmdb:1399', submitted }), { routes: { [titlePath('show', 'tmdb:1399')]: view } });
    const form = await loaded('Request Game of Thrones');
    fireEvent.click(within(form).getByRole('checkbox', { name: 'All seasons' }));
    expect(within(form).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([false, false, false]);
    expect(within(form).getByRole('alert').textContent).toBe('Choose at least one season that exists.');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(true);
    fireEvent.click(within(form).getByRole('checkbox', { name: 'All seasons' }));
    expect(within(form).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([true, true, true]);
    expect(submitted).toEqual([]);
    expect(writes(calls)).toEqual([]);
  });

  it('shows the remaining quota and blocks a request beyond it', async () => {
    const view = titleView({ kind: 'show', catalogueId: 'tmdb:1399', seasons: [season(1, 'none'), season(2, 'none'), season(3, 'none')], rights: rights({ showQuotaRemaining: 2 }) });
    renderWith(dialog({ kind: 'show', catalogueId: 'tmdb:1399' }), { routes: { [titlePath('show', 'tmdb:1399')]: view } });
    const form = await loaded('Request Game of Thrones');
    expect(within(form).getByText('Your quota allows 2 more seasons.')).toBeDefined();
    expect(within(form).getByRole('alert').textContent).toBe('Your quota does not cover this. Wait until older requests leave the period.');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(true);
    fireEvent.click(within(form).getByRole('checkbox', { name: /^Season 3/ }));
    expect(within(form).queryByRole('alert')).toBeNull();
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Request' }).disabled).toBe(false);
  });

  it('says so when nothing is left to request', async () => {
    renderWith(dialog(), { routes: { [titlePath('movie', 'tmdb:603')]: titleView({ availability: { standard: { state: 'requested' }, uhd: { state: 'none' } } }) } });
    const form = await loaded('Request The Matrix');
    expect(within(form).getByText('There is nothing left to request here.')).toBeDefined();
    expect(within(form).queryByRole('button', { name: 'Request' })).toBeNull();
  });

  it('shows why the title cannot be loaded', async () => {
    const closed = { count: 0 };
    renderWith(dialog({ closed }), { handler: (call) => (call.path === titlePath('movie', 'tmdb:603') ? problem(503, 'metadata.provider_unavailable') : undefined) });
    const form = await screen.findByRole('dialog', { name: 'Request The Matrix' });
    expect((await within(form).findByRole('alert')).textContent).toBe('A metadata provider cannot be reached.');
    const close = within(form).getByRole('button', { name: 'Close' });
    expect([close.textContent, close.getAttribute('data-tip'), close.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Close', iconPaths.cross]);
    fireEvent.click(close);
    expect(closed.count).toBe(1);
  });
});

describe('advanced choices', () => {
  const target = (over: Partial<RequestTargetOptions>): RequestTargetOptions => ({
    targetId: 't1', name: 'Movies HD', isDefault: true, qualityProfileId: 4, rootFolderPath: '/movies', tags: [],
    qualityProfiles: [{ id: 4, name: 'HD-1080p' }, { id: 7, name: 'Ultra' }], rootFolders: ['/movies', '/kids'], availableTags: [{ id: 2, name: 'kids' }],
    error: null, ...over,
  });

  it('sends only the request target and the values the user changed', async () => {
    const options = { targets: [target({}), target({ targetId: 't2', name: 'Kids', isDefault: false, rootFolderPath: '/kids', tags: [2] })] };
    const submitted: Submitted[] = [];
    const { calls } = renderWith(dialog({ submitted }), {
      routes: { [titlePath('movie', 'tmdb:603')]: titleView({ rights: rights({ canRequestAdvanced: true }) }), '/api/v1/requests/options': options },
    });
    const form = await loaded('Request The Matrix');
    fireEvent.click(within(form).getByText('More choices'));
    const targetSelect = await within(form).findByLabelText<HTMLSelectElement>('Request target');
    expect([...targetSelect.options].map((o) => o.textContent)).toEqual(['Movies HD (Default)', 'Kids']);
    fireEvent.change(targetSelect, { target: { value: 't2' } });
    expect(within(form).getByLabelText<HTMLSelectElement>('Root folder').value).toBe('/kids');
    expect(within(form).getByRole<HTMLInputElement>('checkbox', { name: 'kids' }).checked).toBe(true);
    fireEvent.change(within(form).getByLabelText('Quality profile'), { target: { value: '7' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Request' }));

    expect(calls.find((c) => c.path === '/api/v1/requests/options')?.search).toBe('?kind=movie&is4K=false');
    expect(submitted).toEqual([{ body: { kind: 'movie', catalogueId: 'tmdb:603', is4K: false, targetId: 't2', qualityProfileId: 7 }, quality: 'standard' }]);
  });

  it('shows the arr error of a request target whose instance does not answer', async () => {
    renderWith(dialog(), {
      routes: {
        [titlePath('movie', 'tmdb:603')]: titleView({ rights: rights({ canRequestAdvanced: true }) }),
        '/api/v1/requests/options': { targets: [target({ error: 'arr.unreachable', qualityProfiles: [], rootFolders: [], availableTags: [] })] },
      },
    });
    const form = await loaded('Request The Matrix');
    fireEvent.click(within(form).getByText('More choices'));
    expect((await within(form).findByRole('alert')).textContent).toBe('The *arr instance cannot be reached.');
    expect(within(form).queryByLabelText('Quality profile')).toBeNull();
  });
});

