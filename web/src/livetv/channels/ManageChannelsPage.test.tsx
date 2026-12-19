import { cleanup, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { liveTvKeys } from '../api';
import type { ChannelSummary, FillerPresetView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, json, renderLiveTv, route, type Call } from '../testHarness';
import { ManageChannelsPage } from './ManageChannelsPage';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const channel = (id: string, number: number | string, name: string, canEdit: boolean): ChannelSummary => ({
  id,
  number,
  name,
  logoUrl: null,
  ageRating: null,
  now: null,
  next: null,
  canEdit,
});

const preset = (canEdit: boolean): FillerPresetView => ({
  id: 'p1',
  ownerUserId: 'u1',
  name: 'Bumpers',
  role: 'postRoll',
  condition: 'always',
  midRollMode: null,
  intervalMinutes: null,
  minSpacingMinutes: 8,
  clipCount: 1,
  order: 'shuffle',
  clipLibraryId: null,
  clipTag: 'bumper',
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  version: 1,
  canEdit,
});

const channels = [channel('c10', '10', 'Ten', true), channel('c2', 2, 'Two', true), channel('c5', 5, 'Foreign', false)];

function renderManage({ canCreate, presets = [], me = false }: { canCreate: boolean; presets?: FillerPresetView[]; me?: boolean }) {
  return renderLiveTv(<ManageChannelsPage />, {
    handler: (call: Call) => {
      if (route(call, 'GET', '/api/v1/channels')) return json(channels);
      if (route(call, 'GET', '/api/v1/livetv/options')) return json({ profiles: [], defaultTimeZone: 'UTC', canCreateChannels: canCreate });
      if (route(call, 'GET', '/api/v1/filler-presets')) return json(presets);
      if (route(call, 'GET', '/api/v1/users/me')) return json({ id: 'u1', name: 'u', role: 'user', canCreateChannels: me });
      return undefined;
    },
  });
}

describe('Manage channels /livetv/channels', () => {
  it('lists only editable channels sorted by number with unique row links and no request per channel', async () => {
    const { calls } = renderManage({ canCreate: false });
    const list = await screen.findByRole('list', { name: 'Your channels' });
    const rows = within(list).getAllByRole('listitem');
    expect(rows.map((r) => r.textContent)).toEqual([expect.stringContaining('Two'), expect.stringContaining('Ten')]);
    expect(within(list).queryByText('Foreign')).toBeNull();
    expect(screen.getByRole('link', { name: 'Edit Two' }).getAttribute('href')).toBe('/livetv/channels/c2');
    expect(screen.getByRole('link', { name: 'Two schedule' }).getAttribute('href')).toBe('/livetv/channels/c2/schedule');
    expect(screen.getByRole('link', { name: 'Ten schedule' }).getAttribute('href')).toBe('/livetv/channels/c10/schedule');
    expect(iconShape(screen.getByRole('link', { name: 'Edit Two' }))).toEqual({ text: '', d: iconPaths.edit });
    expect(iconShape(screen.getByRole('link', { name: 'Two schedule' }))).toEqual({ text: '', d: iconPaths.calendar });
    expect(calls.filter((c) => c.method === 'GET' && c.path.startsWith('/api/v1/channels/'))).toEqual([]);
  });

  it('shows "New channel", presets and clip tags with the create right', async () => {
    renderManage({ canCreate: true });
    expect((await screen.findByRole('link', { name: 'New channel' })).getAttribute('href')).toBe('/livetv/channels/new');
    expect(screen.getByRole('link', { name: 'Filler presets' }).getAttribute('href')).toBe('/livetv/fillers');
    expect(screen.getByRole('link', { name: 'Clip tags' }).getAttribute('href')).toBe('/livetv/clips');
  });

  it('hides "New channel" and clip tags without the effective right, also when the own user says it may create', async () => {
    const { client } = renderManage({ canCreate: false, me: true });
    await screen.findByRole('list', { name: 'Your channels' });
    await waitFor(() => {
      expect(client.getQueryState(liveTvKeys.options)?.status).toBe('success');
      expect(client.getQueryState(liveTvKeys.presets)?.status).toBe('success');
    });
    expect(screen.queryByRole('link', { name: 'New channel' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Clip tags' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Filler presets' })).toBeNull();
  });

  it('keeps the preset link for an owner of a preset without the create right', async () => {
    const { client } = renderManage({ canCreate: false, presets: [preset(true)] });
    expect((await screen.findByRole('link', { name: 'Filler presets' })).getAttribute('href')).toBe('/livetv/fillers');
    await waitFor(() => {
      expect(client.getQueryState(liveTvKeys.options)?.status).toBe('success');
    });
    expect(screen.queryByRole('link', { name: 'New channel' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Clip tags' })).toBeNull();
  });

  it('shows the empty state without editable channels', async () => {
    renderLiveTv(<ManageChannelsPage />, {
      handler: (call) => (route(call, 'GET', '/api/v1/channels') ? json([channel('c5', 5, 'Foreign', false)]) : undefined),
    });
    expect(await screen.findByText('You have no channel to manage yet.')).toBeTruthy();
  });
});
