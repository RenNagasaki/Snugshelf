import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import type { LibraryView } from '../../ui/libraries';
import { liveTvKeys } from '../api';
import type { ClipTagCount, FillerPresetView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, json, problem, renderLiveTv, route, type Call } from '../testHarness';
import { FillerPresetsPage } from './FillerPresetsPage';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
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

const libraries = [library('lib-1', 'Bumpers', 'clips'), library('lib-m', 'Movies', 'movies'), library('lib-2', 'Idents', 'clips')];

const preset = (over: Partial<FillerPresetView> = {}): FillerPresetView => ({
  id: 'p1',
  ownerUserId: 'u1',
  name: 'Breaks',
  role: 'preRoll',
  condition: 'kindChange',
  midRollMode: null,
  intervalMinutes: null,
  minSpacingMinutes: 8,
  clipCount: 2,
  order: 'shuffle',
  clipLibraryId: 'lib-1',
  clipTag: null,
  createdAt: '2026-12-01T10:00:00Z',
  updatedAt: '2026-12-01T10:00:00Z',
  version: '7',
  canEdit: true,
  ...over,
});

interface Setup {
  readonly canCreate?: boolean;
  readonly presets?: FillerPresetView[];
  readonly tags?: () => Response;
  readonly write?: (call: Call) => Response | undefined;
}

/** A fake server: presets live in `state.presets`; a PUT without an override bumps the version and stores the body. */
function renderPage({ canCreate = true, presets = [preset()], tags = () => json([]), write }: Setup = {}) {
  const state = { presets };
  const handler = (call: Call) => {
    if (route(call, 'GET', '/api/v1/livetv/options')) return json({ profiles: [], defaultTimeZone: 'Europe/Berlin', canCreateChannels: canCreate });
    if (route(call, 'GET', '/api/v1/filler-presets')) return json(state.presets);
    if (route(call, 'GET', '/api/v1/libraries')) return json(libraries);
    if (route(call, 'GET', '/api/v1/clips/tags')) return tags();
    const own = write?.(call);
    if (own !== undefined) return own;
    const match = /^\/api\/v1\/filler-presets\/(.+)$/u.exec(call.path);
    if (call.method === 'PUT' && match !== null) {
      const old = state.presets.find((p) => p.id === match[1]);
      if (old === undefined) return problem('filler_preset.not_found', 404);
      const body = call.body as Record<string, unknown>;
      const next: FillerPresetView = { ...old, ...body, version: Number(old.version) + 1 };
      state.presets = state.presets.map((p) => (p.id === old.id ? next : p));
      return json(next);
    }
    return undefined;
  };
  return { ...renderLiveTv(<FillerPresetsPage />, { handler }), state };
}

const calls = (all: readonly Call[], method: string, path: string) => all.filter((c) => route(c, method, path));
const change = (label: string, value: string) => {
  fireEvent.change(screen.getByLabelText(label), { target: { value } });
};
const changedNotice = 'This preset changed in the meantime.';

describe('Filler presets /livetv/fillers', () => {
  it('creates a preset with exactly the filled fields and keeps editing the created one', async () => {
    const created = preset({ id: 'p9', name: 'Morning', role: 'postRoll', condition: 'always', clipCount: 3, clipTag: 'intro night', version: 1 });
    const { calls: all } = renderPage({
      presets: [],
      write: (call) => (route(call, 'POST', '/api/v1/filler-presets') ? json(created, 201) : undefined),
    });
    fireEvent.click(await screen.findByRole('button', { name: 'New preset' }));
    await screen.findByRole('option', { name: 'Bumpers' });
    expect(within(screen.getByLabelText('Clip library')).getAllByRole('option').map((o) => o.textContent)).toEqual(['No library', 'Bumpers', 'Idents']);
    change('Name', '  Morning ');
    change('Role', 'postRoll');
    change('Clips per filler', '3');
    change('Clip library', 'lib-2');
    change('Clip tag', '  Intro  Night ');
    fireEvent.click(screen.getByRole('button', { name: 'Create preset' }));

    await screen.findByText('Preset created.');
    expect(calls(all, 'POST', '/api/v1/filler-presets').map((c) => c.body)).toEqual([
      {
        name: 'Morning',
        role: 'postRoll',
        condition: 'always',
        clipCount: 3,
        order: 'shuffle',
        minSpacingMinutes: 8,
        clipLibraryId: 'lib-2',
        clipTag: 'intro night',
      },
    ]);
    expect(screen.getByRole('heading', { name: 'Preset Morning' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Save preset' })).toBeDefined();
  });

  it('refuses a preset without library and tag before any request', async () => {
    const { calls: all } = renderPage({ presets: [] });
    fireEvent.click(await screen.findByRole('button', { name: 'New preset' }));
    change('Name', 'Empty');
    fireEvent.click(screen.getByRole('button', { name: 'Create preset' }));
    const text = await screen.findByText('Choose a clip library, a tag or both.');
    expect(screen.getByLabelText('Clip library').getAttribute('aria-describedby')).toBe(text.id);
    expect(calls(all, 'POST', '/api/v1/filler-presets')).toHaveLength(0);
  });

  it('shows the mid-roll fields only for the break role', async () => {
    renderPage({ presets: [] });
    fireEvent.click(await screen.findByRole('button', { name: 'New preset' }));
    expect(screen.queryByLabelText('Interval in minutes')).toBeNull();
    expect(screen.queryByLabelText('Breaks')).toBeNull();
    change('Role', 'midRoll');
    expect(screen.getByLabelText('Interval in minutes')).toBeDefined();
    expect(within(screen.getByLabelText('Plays')).getAllByRole('option').map((o) => o.textContent)).toEqual(['Always']);
    change('Role', 'ident');
    expect(screen.queryByLabelText('Interval in minutes')).toBeNull();
    expect(within(screen.getByLabelText('Plays')).getAllByRole('option')).toHaveLength(3);
  });

  it('hides "New preset" without the create right while an own preset stays editable', async () => {
    const { calls: all } = renderPage({
      canCreate: false,
      presets: [preset(), preset({ id: 'p2', name: 'Foreign', canEdit: false })],
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    expect(screen.queryByRole('button', { name: 'New preset' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Edit Foreign' })).toBeNull();
    change('Name', 'Breaks 2');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await screen.findByText('Preset saved.');
    expect(calls(all, 'PUT', '/api/v1/filler-presets/p1').map((c) => c.body)).toEqual([
      {
        name: 'Breaks 2',
        role: 'preRoll',
        condition: 'kindChange',
        clipCount: 2,
        order: 'shuffle',
        minSpacingMinutes: 8,
        clipLibraryId: 'lib-1',
        clipTag: null,
        version: '7',
      },
    ]);
  });

  it('saves twice in one editor with the version of the first response and no change notice', async () => {
    const { calls: all } = renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    change('Name', 'Late breaks');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await screen.findByText('Preset saved.');
    await waitFor(() => {
      expect(calls(all, 'GET', '/api/v1/filler-presets')).toHaveLength(2);
    });
    await screen.findByRole('button', { name: 'Edit Late breaks' });

    change('Clips per filler', '4');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await screen.findByText('Preset saved.');
    await waitFor(() => {
      expect(calls(all, 'GET', '/api/v1/filler-presets')).toHaveLength(3);
    });
    const puts = calls(all, 'PUT', '/api/v1/filler-presets/p1').map((c) => c.body as Record<string, unknown>);
    expect(puts.map((b) => [b.version, b.name, b.clipCount])).toEqual([
      ['7', 'Late breaks', 2],
      [8, 'Late breaks', 4],
    ]);
    expect(screen.queryByText(changedNotice)).toBeNull();
    expect(screen.getByRole('button', { name: 'Save preset' }).hasAttribute('disabled')).toBe(true);
  });

  it('keeps the opened version after a foreign change, shows the notice and reloads on request', async () => {
    const { calls: all, client, state } = renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    state.presets = [preset({ name: 'Renamed elsewhere', version: '8' })];
    await client.invalidateQueries({ queryKey: liveTvKeys.presets });
    await screen.findByText(changedNotice);
    expect(screen.getByLabelText<HTMLInputElement>('Name').value).toBe('Breaks');

    change('Clips per filler', '5');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await waitFor(() => {
      expect(calls(all, 'PUT', '/api/v1/filler-presets/p1')).toHaveLength(1);
    });
    expect((calls(all, 'PUT', '/api/v1/filler-presets/p1')[0]?.body as Record<string, unknown>).version).toBe('7');
  });

  it('reloads the preset from the notice', async () => {
    const { client, state } = renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    state.presets = [preset({ name: 'Renamed elsewhere', version: '8' })];
    await client.invalidateQueries({ queryKey: liveTvKeys.presets });
    fireEvent.click(await screen.findByRole('button', { name: 'Reload preset' }));
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>('Name').value).toBe('Renamed elsewhere');
    });
    expect(screen.queryByText(changedNotice)).toBeNull();
  });

  it('shows the 409 text and reloads to the stored version', async () => {
    const { calls: all, state } = renderPage({
      write: (call) => (call.method === 'PUT' ? problem('filler_preset.version_conflict', 409) : undefined),
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    change('Name', 'Mine');
    state.presets = [preset({ name: 'Theirs', version: '9' })];
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    expect((await screen.findByRole('alert')).textContent).toBe('The filler preset changed in the meantime. Reload it and try again.');
    fireEvent.click(screen.getByRole('button', { name: 'Reload preset' }));
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>('Name').value).toBe('Theirs');
    });
    expect(screen.queryByRole('alert')).toBeNull();
    change('Name', 'Mine again');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await waitFor(() => {
      expect(calls(all, 'PUT', '/api/v1/filler-presets/p1')).toHaveLength(2);
    });
    expect((calls(all, 'PUT', '/api/v1/filler-presets/p1')[1]?.body as Record<string, unknown>).version).toBe('9');
  });

  it('shows the 404 text', async () => {
    renderPage({ write: (call) => (call.method === 'PUT' ? problem('filler_preset.not_found', 404) : undefined) });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    change('Name', 'Gone');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    expect((await screen.findByRole('alert')).textContent).toBe('This filler preset does not exist.');
  });

  it('shows a refused role change at the role field', async () => {
    renderPage({ write: (call) => (call.method === 'PUT' ? problem('request.invalid', 400, { field: 'role' }) : undefined) });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    change('Role', 'postRoll');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    const text = await screen.findByText('The role cannot change while a channel uses this preset.');
    const role = screen.getByLabelText('Role');
    expect(role.getAttribute('aria-invalid')).toBe('true');
    expect(role.getAttribute('aria-describedby')).toBe(text.id);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('deletes only after the inline confirmation', async () => {
    const { calls: all, state } = renderPage({
      write: (call) => {
        if (!route(call, 'DELETE', '/api/v1/filler-presets/p1')) return undefined;
        state.presets = [];
        return new Response(null, { status: 204 });
      },
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    expect(iconShape(screen.getByRole('button', { name: 'Close editor' }))).toEqual({ text: '', d: iconPaths.cross });
    expect(iconShape(screen.getByRole('button', { name: 'Delete preset' }))).toEqual({ text: '', d: iconPaths.trash });
    fireEvent.click(screen.getByRole('button', { name: 'Delete preset' }));
    expect(screen.getByRole('group', { name: 'Delete the preset Breaks? Channels that use it lose this filler.' })).toBeDefined();
    expect(calls(all, 'DELETE', '/api/v1/filler-presets/p1')).toHaveLength(0);
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    await screen.findByText('Preset Breaks deleted.');
    expect(calls(all, 'DELETE', '/api/v1/filler-presets/p1')).toHaveLength(1);
    expect(screen.queryByLabelText('Name')).toBeNull();
    await screen.findByText('No filler presets yet.');
  });

  it('warns about a clip library the caller cannot see and keeps it', async () => {
    const { calls: all } = renderPage({ presets: [preset({ clipLibraryId: 'lib-gone' })] });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    await screen.findByText('This preset uses a clip library you cannot see. Saving keeps it.');
    const select = screen.getByLabelText<HTMLSelectElement>('Clip library');
    expect(select.value).toBe('lib-gone');
    expect(select.selectedOptions[0]?.textContent).toBe('Library not available');
    change('Name', 'Kept');
    fireEvent.click(screen.getByRole('button', { name: 'Save preset' }));
    await screen.findByText('Preset saved.');
    expect((calls(all, 'PUT', '/api/v1/filler-presets/p1')[0]?.body as Record<string, unknown>).clipLibraryId).toBe('lib-gone');
  });

  it('shows no warning for a library the caller sees', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    await screen.findByRole('option', { name: 'Bumpers' });
    expect(screen.queryByText('This preset uses a clip library you cannot see. Saving keeps it.')).toBeNull();
  });

  it('offers tag suggestions of the chosen library', async () => {
    const counts: ClipTagCount[] = [
      { tag: 'bumper', count: 3 },
      { tag: 'night', count: '1' },
    ];
    const { calls: all } = renderPage({ tags: () => json(counts) });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    const input = screen.getByLabelText('Clip tag');
    await waitFor(() => {
      const list = document.getElementById(input.getAttribute('list') ?? '');
      expect([...(list?.querySelectorAll('option') ?? [])].map((o) => o.value)).toEqual(['bumper', 'night']);
    });
    expect(calls(all, 'GET', '/api/v1/clips/tags').map((c) => c.query.get('libraryId'))).toEqual(['lib-1']);
  });

  it('drops only the suggestions when /clips/tags answers 403', async () => {
    const { calls: all } = renderPage({ tags: () => problem('channel.create_forbidden', 403) });
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Breaks' }));
    await waitFor(() => {
      expect(calls(all, 'GET', '/api/v1/clips/tags')).toHaveLength(1);
    });
    const input = screen.getByLabelText('Clip tag');
    expect(document.getElementById(input.getAttribute('list') ?? '')?.querySelectorAll('option')).toHaveLength(0);
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByText('You may not create channels. An admin can allow it.')).toBeNull();
    expect(screen.getByRole('button', { name: 'Save preset' })).toBeDefined();
  });
});
