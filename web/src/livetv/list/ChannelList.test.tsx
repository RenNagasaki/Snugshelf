import { cleanup, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import type { ChannelSummary } from '../model';
import { renderLiveTv } from '../testHarness';
import { ChannelList } from './ChannelList';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const channel: ChannelSummary = { id: 'c1', number: 1, name: 'One', logoUrl: null, ageRating: null, now: null, next: null, canEdit: false };

describe('ChannelList IPTV hint', () => {
  it('links from the channel list to the devices page for an API key', async () => {
    renderLiveTv(<ChannelList channels={[channel]} refetch={() => undefined} />, { handler: () => undefined });

    const link = await screen.findByRole('link', { name: 'Create an API key' });
    expect(link.getAttribute('href')).toBe('/devices');
    expect(link.closest('p')?.textContent).toBe('You can also watch the channels in an IPTV app. Create an API key');
  });

  it('shows no hint while no channel is on air', async () => {
    renderLiveTv(<ChannelList channels={[]} refetch={() => undefined} />, { handler: () => undefined });

    await screen.findByText('No channel is on air here yet.');
    expect(screen.queryByRole('link', { name: 'Create an API key' })).toBeNull();
  });
});
