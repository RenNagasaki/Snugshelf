import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { liveTvKeys } from '../api';
import type { ChannelView, LiveTvOptionsView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, admin, json, problem, renderLiveTv, route, type Call, type Handler } from '../testHarness';
import { ChannelEditorPage } from './ChannelEditorPage';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const options: LiveTvOptionsView = {
  profiles: [
    { key: 'sd', width: '1280', height: 720, fps: 25, videoBitrate: 3_000_000 },
    { key: 'hd', width: 1920, height: 1080, fps: '50', videoBitrate: 6_000_000 },
  ],
  defaultTimeZone: 'Europe/Berlin',
  canCreateChannels: true,
};

const languages = [
  { code: 'eng', bcp47: 'en' },
  { code: 'ger', bcp47: 'de' },
];

const users = [
  { id: 'u1', name: 'owner' },
  { id: 'u2', name: 'anna' },
  { id: 'u4', name: 'ben' },
];

const view = (over: Partial<ChannelView> = {}): ChannelView => ({
  id: 'c1',
  number: '7',
  name: 'Movies',
  description: 'Old films',
  ownerUserId: 'u1',
  visibility: 'private',
  memberIds: [],
  playback: 'default',
  timeZone: 'Etc/UTC',
  roundStartMinutes: null,
  profileKey: 'hd',
  lowProfileKey: null,
  audioLanguage: null,
  subtitleRule: 'off',
  subtitleLanguage: null,
  logoUrl: null,
  logoPosition: 'topLeft',
  logoMode: 'always',
  ageRating: null,
  hasUnrated: false,
  ratingStale: false,
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  version: '41',
  canEdit: true,
  ...over,
});

/** Answers the read endpoints of the editor; `extra` first. `channel()` is read on every request (refetches). */
function handler(channel: () => Response, extra: Handler = () => undefined): Handler {
  return async (call: Call) => {
    const answer = await extra(call);
    if (answer !== undefined) return answer;
    if (route(call, 'GET', '/api/v1/channels/c1')) return channel();
    if (route(call, 'GET', '/api/v1/livetv/options')) return json(options);
    if (route(call, 'GET', '/api/v1/livetv/users')) return json(users);
    if (route(call, 'GET', '/api/v1/playback/languages')) return json(languages);
    return problem('request.not_implemented', 501);
  };
}

const calls = (all: readonly Call[], method: string, path: string) => all.filter((c) => route(c, method, path));
const field = (label: string) => screen.getByLabelText(label);
const optionTexts = (label: string) => within(field(label)).getAllByRole('option').map((o) => o.textContent);
const save = () => {
  fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));
};
const changed = 'This channel changed in the meantime.';

function deferred() {
  let resolve: (response: Response) => void = () => undefined;
  const promise = new Promise<Response>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

function renderEdit(state: { current: ChannelView }, extra?: Handler, auth = undefined as typeof admin | undefined) {
  return renderLiveTv(<ChannelEditorPage id="c1" />, { handler: handler(() => json(state.current), extra), ...(auth === undefined ? {} : { auth }) });
}

async function settled(client: ReturnType<typeof renderEdit>['client'], all: readonly Call[], before: number) {
  await waitFor(() => {
    expect(calls(all, 'GET', '/api/v1/channels/c1').length).toBeGreaterThan(before);
    expect(client.getQueryState(liveTvKeys.channel('c1'))?.fetchStatus).toBe('idle');
  });
}

describe('Create /livetv/channels/new', () => {
  const renderCreate = (extra?: Handler) => renderLiveTv(<ChannelEditorPage />, { handler: handler(() => json(view()), extra) });

  it('lists the profiles in order with the first preselected, names the server time zone and has no logo control', async () => {
    renderCreate();
    await screen.findByRole('form', { name: 'New channel' });
    expect(optionTexts('Quality profile')).toEqual(['sd (1280x720, 25 fps)', 'hd (1920x1080, 50 fps)']);
    expect((field('Quality profile') as HTMLSelectElement).value).toBe('sd');
    expect(optionTexts('Low quality profile')[0]).toBe('None');
    const zone = field('Time zone') as HTMLSelectElement;
    expect(zone.value).toBe('');
    expect(zone.options[0]?.textContent).toBe('Server time zone (Europe/Berlin)');
    expect(screen.queryByLabelText('Upload a logo')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete channel' })).toBeNull();
  });

  it('sends exactly the filled fields and opens the schedule of the new channel', async () => {
    const { calls: all, router } = renderCreate((call) => (route(call, 'POST', '/api/v1/channels') ? json(view({ id: 'new-1' }), 201) : undefined));
    await screen.findByRole('form', { name: 'New channel' });
    fireEvent.change(field('Name'), { target: { value: ' News ' } });
    fireEvent.change(field('Channel number'), { target: { value: '7001' } });
    fireEvent.change(field('Playback'), { target: { value: 'clientStitching' } });
    fireEvent.change(field('Round start times'), { target: { value: '15' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create channel' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/livetv/channels/new-1/schedule');
    });
    expect(calls(all, 'POST', '/api/v1/channels').map((c) => c.body)).toEqual([
      { name: 'News', number: 7001, visibility: 'private', playback: 'clientStitching', profileKey: 'sd', subtitleRule: 'off', roundStartMinutes: 15, logoPosition: 'topLeft', logoMode: 'always' },
    ]);
  });

  it('shows 403 create_forbidden', async () => {
    renderCreate((call) => (route(call, 'POST', '/api/v1/channels') ? problem('channel.create_forbidden', 403) : undefined));
    await screen.findByRole('form', { name: 'New channel' });
    fireEvent.change(field('Name'), { target: { value: 'News' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create channel' }));
    expect(await screen.findByText('You may not create channels. An admin can allow it.')).toBeTruthy();
  });

  it('shows 409 number_taken at the number field', async () => {
    renderCreate((call) => (route(call, 'POST', '/api/v1/channels') ? problem('channel.number_taken', 409) : undefined));
    await screen.findByRole('form', { name: 'New channel' });
    fireEvent.change(field('Name'), { target: { value: 'News' } });
    fireEvent.change(field('Channel number'), { target: { value: '3' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create channel' }));
    await waitFor(() => {
      expect(field('Channel number').getAttribute('aria-invalid')).toBe('true');
    });
    expect(field('Channel number').getAttribute('aria-describedby')).toContain('error');
    expect(screen.getByText('This channel number is taken. Choose another one.')).toBeTruthy();
    expect(field('Name').getAttribute('aria-invalid')).toBeNull();
  });

  it('requires the subtitle language for the rule language before any request', async () => {
    const { calls: all } = renderCreate();
    await screen.findByRole('form', { name: 'New channel' });
    fireEvent.change(field('Name'), { target: { value: 'News' } });
    fireEvent.change(field('Subtitles'), { target: { value: 'language' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create channel' }));
    expect(await screen.findByText('Choose a subtitle language for this subtitle rule.')).toBeTruthy();
    expect(calls(all, 'POST', '/api/v1/channels')).toEqual([]);
  });

  it('marks the input named by the field of a 400', async () => {
    renderCreate((call) => (route(call, 'POST', '/api/v1/channels') ? problem('request.invalid', 400, { field: 'description' }) : undefined));
    await screen.findByRole('form', { name: 'New channel' });
    fireEvent.change(field('Name'), { target: { value: 'News' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create channel' }));
    await waitFor(() => {
      expect(field('Description').getAttribute('aria-invalid')).toBe('true');
    });
    expect(field('Name').getAttribute('aria-invalid')).toBeNull();
  });
});

describe('Edit /livetv/channels/$id', () => {
  it('keeps the baseline after a foreign refetch, sends the old version and only the name, and shows the change', async () => {
    const state = { current: view() };
    const { calls: all, send } = renderEdit(state, (call) => (route(call, 'PATCH', '/api/v1/channels/c1') ? problem('channel.version_conflict', 409) : undefined));
    await screen.findByDisplayValue('Movies');
    state.current = view({ version: '42', description: 'Changed elsewhere' });
    send('channel', { channelId: 'c1', change: 'updated' });
    expect(await screen.findByText(changed)).toBeTruthy();
    expect((field('Description') as HTMLTextAreaElement).value).toBe('Old films');
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', name: 'Films' }]);
    });
  });

  it('saves twice in one editor with the own version and no change notice', async () => {
    const state = { current: view() };
    const pending = deferred();
    let patches = 0;
    const { calls: all, send, client } = renderEdit(state, (call) => {
      if (!route(call, 'PATCH', '/api/v1/channels/c1')) return undefined;
      patches += 1;
      if (patches === 1) {
        state.current = view({ version: '42', name: 'Films' });
        return json(state.current);
      }
      if (patches === 2) {
        state.current = view({ version: '43', name: 'Films', description: 'New' });
        return json(state.current);
      }
      return pending.promise;
    });
    await screen.findByDisplayValue('Movies');
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    expect(await screen.findByText('The channel is saved.')).toBeTruthy();

    let before = calls(all, 'GET', '/api/v1/channels/c1').length;
    send('channel', { channelId: 'c1', change: 'updated' });
    await settled(client, all, before);
    expect(screen.queryByText(changed)).toBeNull();

    fireEvent.change(field('Description'), { target: { value: 'New' } });
    save();
    await screen.findByText('The channel is saved.');
    expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([
      { version: '41', name: 'Films' },
      { version: '42', description: 'New' },
    ]);

    fireEvent.change(field('Name'), { target: { value: 'Cinema' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1')).toHaveLength(3);
    });
    state.current = view({ version: '44', name: 'Cinema', description: 'New' });
    before = calls(all, 'GET', '/api/v1/channels/c1').length;
    send('channel', { channelId: 'c1', change: 'updated' });
    await settled(client, all, before);
    expect(screen.queryByText(changed)).toBeNull();
    pending.resolve(json(state.current));
    await screen.findByText('The channel is saved.');
    expect(calls(all, 'PATCH', '/api/v1/channels/c1')[2]?.body).toEqual({ version: '43', name: 'Cinema' });
    expect(screen.queryByText(changed)).toBeNull();
  });

  it('shows rating changes of the live query without a version change and without a notice', async () => {
    const state = { current: view({ ageRating: null, hasUnrated: true }) };
    const { calls: all, send, client } = renderEdit(state);
    expect(await screen.findByText('Not rated')).toBeTruthy();
    expect(screen.getByText('Contains unrated titles.')).toBeTruthy();
    state.current = view({ ageRating: '16', ratingStale: true });
    const before = calls(all, 'GET', '/api/v1/channels/c1').length;
    send('channel', { channelId: 'c1', change: 'updated' });
    await settled(client, all, before);
    expect(screen.getByText('16+')).toBeTruthy();
    expect(screen.getByText('The rating is being checked; until then only the owner and admins see the channel.')).toBeTruthy();
    expect(screen.queryByText('Contains unrated titles.')).toBeNull();
    expect(screen.queryByText(changed)).toBeNull();
  });

  it('offers a reload after a 409 version conflict and edits the reloaded channel', async () => {
    const state = { current: view() };
    const { calls: all } = renderEdit(state, (call) => (route(call, 'PATCH', '/api/v1/channels/c1') ? problem('channel.version_conflict', 409) : undefined));
    await screen.findByDisplayValue('Movies');
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    expect(await screen.findByText('The channel changed in the meantime. Reload it and try again.')).toBeTruthy();
    state.current = view({ version: '50', name: 'Renamed' });
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
    expect(await screen.findByDisplayValue('Renamed')).toBeTruthy();
    expect(screen.queryByText('The channel changed in the meantime. Reload it and try again.')).toBeNull();
    fireEvent.change(field('Description'), { target: { value: 'x' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').at(-1)?.body).toEqual({ version: '50', description: 'x' });
    });
  });

  it('keeps a stored Etc/UTC selected without an empty choice and never sends it unchanged', async () => {
    const state = { current: view({ timeZone: 'Etc/UTC' }) };
    const { calls: all } = renderEdit(state, (call) => (route(call, 'PATCH', '/api/v1/channels/c1') ? json(view({ version: '42', name: 'Films' })) : undefined));
    await screen.findByDisplayValue('Movies');
    const zone = field('Time zone') as HTMLSelectElement;
    expect(zone.value).toBe('Etc/UTC');
    expect([...zone.options].some((o) => o.value === '')).toBe(false);
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', name: 'Films' }]);
    });
  });

  it('saves an edit of the owner without the create right', async () => {
    const state = { current: view() };
    const { calls: all } = renderEdit(state, (call) => {
      if (route(call, 'GET', '/api/v1/livetv/options')) return json({ ...options, canCreateChannels: false });
      return route(call, 'PATCH', '/api/v1/channels/c1') ? json(view({ version: '42', name: 'Films' })) : undefined;
    });
    await screen.findByDisplayValue('Movies');
    await waitFor(() => {
      expect(calls(all, 'GET', '/api/v1/livetv/options')).toHaveLength(1);
    });
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', name: 'Films' }]);
    });
  });

  it('refuses an emptied number before any request', async () => {
    const state = { current: view() };
    const { calls: all } = renderEdit(state);
    await screen.findByDisplayValue('Movies');
    fireEvent.change(field('Channel number'), { target: { value: '' } });
    save();
    expect(await screen.findByText('Enter a channel number of at least 1.')).toBeTruthy();
    expect(calls(all, 'PATCH', '/api/v1/channels/c1')).toEqual([]);
  });

  it('labels a stored profile missing from the options as not configured', async () => {
    renderEdit({ current: view({ profileKey: 'uhd' }) });
    await screen.findByDisplayValue('Movies');
    expect((field('Quality profile') as HTMLSelectElement).value).toBe('uhd');
    expect(optionTexts('Quality profile')).toEqual(['sd (1280x720, 25 fps)', 'hd (1920x1080, 50 fps)', 'uhd (not configured)']);
  });

  it('shows the owner select to admins only, with a stored inactive owner that is never sent', async () => {
    const state = { current: view({ ownerUserId: 'gone' }) };
    const { calls: all } = renderEdit(state, (call) => (route(call, 'PATCH', '/api/v1/channels/c1') ? json(view({ version: '42' })) : undefined), admin);
    await screen.findByDisplayValue('Movies');
    await waitFor(() => {
      expect(optionTexts('Owner')).toEqual(['owner', 'anna', 'ben', 'Inactive user']);
    });
    expect((field('Owner') as HTMLSelectElement).value).toBe('gone');
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', name: 'Films' }]);
    });
    fireEvent.change(field('Owner'), { target: { value: 'u4' } });
    expect(screen.getByRole('button', { name: 'Save changes' }).hasAttribute('disabled')).toBe(false);
    cleanup();

    renderEdit({ current: view() });
    await screen.findByDisplayValue('Movies');
    expect(screen.queryByLabelText('Owner')).toBeNull();
  });

  it('lists members from the directory without the owner and sends the checked ids without inactive ones', async () => {
    const state = { current: view({ visibility: 'selected', memberIds: ['u2', 'gone'] }) };
    const { calls: all } = renderEdit(state, (call) => (route(call, 'PATCH', '/api/v1/channels/c1') ? json(view({ version: '42' })) : undefined));
    const members = await screen.findByRole('group', { name: 'Members' });
    await waitFor(() => {
      expect(within(members).getAllByRole('checkbox')).toHaveLength(2);
    });
    expect(within(members).queryByLabelText('owner')).toBeNull();
    expect(within(members).getByLabelText<HTMLInputElement>('anna').checked).toBe(true);
    expect(within(members).getByText('1 member is no longer active and will be removed on save.')).toBeTruthy();
    fireEvent.click(within(members).getByLabelText('ben'));
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', memberIds: ['u2', 'u4'] }]);
    });
  });

  it('shows a 403 of the directory and sends no members', async () => {
    const state = { current: view({ visibility: 'selected', memberIds: ['u2'] }) };
    const { calls: all } = renderEdit(state, (call) => {
      if (route(call, 'GET', '/api/v1/livetv/users')) return problem('channel.edit_forbidden', 403);
      if (route(call, 'PATCH', '/api/v1/channels/c1')) return json(view({ version: '42' }));
      return undefined;
    });
    const members = await screen.findByRole('group', { name: 'Members' });
    expect(await within(members).findByText('Only the owner and admins can change this channel.')).toBeTruthy();
    expect(within(members).queryAllByRole('checkbox')).toEqual([]);
    fireEvent.change(field('Name'), { target: { value: 'Films' } });
    save();
    await waitFor(() => {
      expect(calls(all, 'PATCH', '/api/v1/channels/c1').map((c) => c.body)).toEqual([{ version: '41', name: 'Films' }]);
    });
  });
});

describe('Logo', () => {
  const png = (bytes: number | string, type = 'image/png') => new File([typeof bytes === 'string' ? bytes : new Uint8Array(bytes)], 'logo.png', { type });

  it('refuses another type and a larger file before any request', async () => {
    const { calls: all } = renderEdit({ current: view() });
    const input = await screen.findByLabelText('Upload a logo');
    fireEvent.change(input, { target: { files: [png('GIF', 'image/gif')] } });
    expect(await screen.findByText('The logo must be a PNG or WebP image.')).toBeTruthy();
    fireEvent.change(input, { target: { files: [png(1_048_577, 'image/webp')] } });
    expect(await screen.findByText('The logo is too large: at most 1 MiB and 1024 pixels per side.')).toBeTruthy();
    expect(calls(all, 'PUT', '/api/v1/channels/c1/logo')).toEqual([]);
  });

  it('sends the file with its type and shows the new logo, then deletes it', async () => {
    const state = { current: view() };
    const { calls: all } = renderEdit(state, (call) => {
      if (route(call, 'PUT', '/api/v1/channels/c1/logo')) {
        state.current = view({ logoUrl: '/api/v1/channels/c1/logo?st=new' });
        return json({ logoUrl: '/api/v1/channels/c1/logo?st=new' });
      }
      if (route(call, 'DELETE', '/api/v1/channels/c1/logo')) {
        state.current = view();
        return new Response(null, { status: 204 });
      }
      return undefined;
    });
    fireEvent.change(await screen.findByLabelText('Upload a logo'), { target: { files: [png('PNGDATA')] } });
    const preview = await screen.findByRole('img', { name: 'Current logo' });
    expect(preview.getAttribute('src')).toBe('/api/v1/channels/c1/logo?st=new');
    expect(calls(all, 'PUT', '/api/v1/channels/c1/logo').map((c) => [c.contentType, c.body])).toEqual([['image/png', 'PNGDATA']]);

    expect(iconShape(screen.getByRole('button', { name: 'Remove logo' }))).toEqual({ text: '', d: iconPaths.cross });
    fireEvent.click(screen.getByRole('button', { name: 'Remove logo' }));
    await waitFor(() => {
      expect(screen.queryByRole('img', { name: 'Current logo' })).toBeNull();
    });
    expect(calls(all, 'DELETE', '/api/v1/channels/c1/logo')).toHaveLength(1);
  });

  it.each([
    [413, 'logo.too_large', 'The logo is too large: at most 1 MiB and 1024 pixels per side.'],
    [415, 'logo.unsupported', 'The logo must be a PNG or WebP image.'],
  ])('shows the server answer %i', async (status, code, text) => {
    renderEdit({ current: view() }, (call) => (route(call, 'PUT', '/api/v1/channels/c1/logo') ? problem(code, status) : undefined));
    fireEvent.change(await screen.findByLabelText('Upload a logo'), { target: { files: [png('PNGDATA')] } });
    expect(await screen.findByText(text)).toBeTruthy();
  });
});

describe('Delete and reset', () => {
  it('deletes only after the confirmation and opens the management list', async () => {
    const { calls: all, router } = renderEdit({ current: view() }, (call) => (route(call, 'DELETE', '/api/v1/channels/c1') ? new Response(null, { status: 204 }) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Delete channel' }));
    expect(calls(all, 'DELETE', '/api/v1/channels/c1')).toEqual([]);
    expect(screen.getByText('Delete this channel with its schedule for good?')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/livetv/channels');
    });
    expect(calls(all, 'DELETE', '/api/v1/channels/c1')).toHaveLength(1);
  });

  it('resets only after the confirmation and shows the accepted notice', async () => {
    const { calls: all } = renderEdit({ current: view() }, (call) => (route(call, 'POST', '/api/v1/channels/c1/reset') ? new Response(null, { status: 202 }) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Reset schedule' }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('button', { name: 'Yes, reset' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Reset schedule' }));
    expect(calls(all, 'POST', '/api/v1/channels/c1/reset')).toEqual([]);
    fireEvent.click(screen.getByRole('button', { name: 'Yes, reset' }));
    expect(await screen.findByText('The schedule is being planned again.')).toBeTruthy();
    expect(calls(all, 'POST', '/api/v1/channels/c1/reset')).toHaveLength(1);
  });
});

describe('Forbidden and unknown channels', () => {
  it('shows edit_forbidden without a form for canEdit false', async () => {
    renderEdit({ current: view({ canEdit: false }) });
    expect(await screen.findByText('Only the owner and admins can change this channel.')).toBeTruthy();
    expect(screen.queryByRole('form')).toBeNull();
  });

  it('shows not_found without a form for a 404', async () => {
    renderLiveTv(<ChannelEditorPage id="c1" />, { handler: handler(() => problem('channel.not_found', 404)) });
    expect(await screen.findByText('This channel does not exist or you cannot see it.')).toBeTruthy();
    expect(screen.queryByRole('form')).toBeNull();
  });

  it('shows not_found after a removed event', async () => {
    const state = { gone: false };
    const { send } = renderLiveTv(<ChannelEditorPage id="c1" />, { handler: handler(() => (state.gone ? problem('channel.not_found', 404) : json(view()))) });
    await screen.findByDisplayValue('Movies');
    state.gone = true;
    send('channel', { channelId: 'c1', change: 'removed' });
    expect(await screen.findByText('This channel does not exist or you cannot see it.')).toBeTruthy();
    expect(screen.queryByRole('form')).toBeNull();
  });
});
