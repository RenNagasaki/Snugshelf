import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import type { TFunction } from 'i18next';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import type { ChannelAudioTracks } from '../model';
import { json, problem, renderLiveTv, route, type Call, type Handler } from '../testHarness';
import { AudioTrackPicker, versionLabel } from './AudioTrackPicker';

let t: TFunction;

beforeAll(async () => {
  t = (await initI18n(['en'])).t;
});

afterEach(() => {
  cleanup();
});

const tracksPath = '/api/v1/channels/c1/audio-pins/m1';

const twoTracks = (over: Partial<ChannelAudioTracks> = {}): ChannelAudioTracks => ({
  itemId: 'm1',
  title: 'Two Audio Probe',
  mediaVersionId: 'v1',
  versions: [{ id: 'v1', isDefault: true, width: 1920, height: 1080, runtimeTicks: 300_000_000 }],
  tracks: [
    { index: 1, language: 'en', title: null, channels: 2, codec: 'aac', isDefault: true },
    { index: '2', language: 'de', title: 'Comedy dub', channels: '6', codec: 'ac3', isDefault: false },
  ],
  pinnedIndex: null,
  ruleIndex: 1,
  ...over,
});

function renderPicker(handler: Handler, onSaved?: () => void) {
  return renderLiveTv(<AudioTrackPicker channelId="c1" itemId="m1" {...(onSaved === undefined ? {} : { onSaved })} />, { handler });
}

const radios = () =>
  screen.getAllByRole<HTMLInputElement>('radio').map((radio) => ({ label: radio.closest('label')?.textContent, checked: radio.checked }));

const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET').map((c) => ({ method: c.method, path: c.path, body: c.body }));

describe('AudioTrackPicker', () => {
  it('lists the rule option and every embedded track with the rule track marked; without a pin the rule is chosen', async () => {
    renderPicker((call) => (route(call, 'GET', tracksPath) ? json(twoTracks()) : undefined));
    await screen.findByRole('group', { name: 'Audio track' });
    expect(radios()).toEqual([
      { label: 'Channel rule (English · aac 2ch)', checked: true },
      { label: 'English · aac 2ch (channel rule)', checked: false },
      { label: 'German · Comedy dub · ac3 6ch', checked: false },
    ]);
    expect(screen.queryByLabelText('Version')).toBeNull();
    expect(screen.getByText('Applies from one of the next programs.')).toBeTruthy();
  });

  it('marks the pinned track and chooses it; saving another track sends the PUT with index and version', async () => {
    let saved = false;
    const { calls } = renderPicker(
      (call) => {
        if (route(call, 'GET', tracksPath)) return json(twoTracks({ pinnedIndex: 1 }));
        if (route(call, 'PUT', tracksPath)) return json(twoTracks({ pinnedIndex: 2 }));
        return undefined;
      },
      () => {
        saved = true;
      },
    );
    await screen.findByRole('group', { name: 'Audio track' });
    expect(radios()).toEqual([
      { label: 'Channel rule (English · aac 2ch)', checked: false },
      { label: 'English · aac 2ch (set for this channel, channel rule)', checked: true },
      { label: 'German · Comedy dub · ac3 6ch', checked: false },
    ]);
    fireEvent.click(screen.getByRole('radio', { name: /^German/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
    expect(await screen.findByText('The audio track is saved.')).toBeTruthy();
    expect(writes(calls)).toEqual([{ method: 'PUT', path: tracksPath, body: { streamIndex: 2, mediaVersionId: 'v1' } }]);
    expect(saved).toBe(true);
    // The save invalidates the tracks: the picker asks again.
    await waitFor(() => {
      expect(calls.filter((c) => route(c, 'GET', tracksPath))).toHaveLength(2);
    });
  });

  it('"Channel rule" removes the pin with DELETE', async () => {
    const { calls } = renderPicker((call) => {
      if (route(call, 'GET', tracksPath)) return json(twoTracks({ pinnedIndex: 2 }));
      if (route(call, 'DELETE', tracksPath)) return new Response(null, { status: 204 });
      return undefined;
    });
    fireEvent.click(await screen.findByRole('radio', { name: /^Channel rule/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
    expect(await screen.findByText('The audio track is saved.')).toBeTruthy();
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: tracksPath, body: undefined }]);
  });

  it('offers the version select only with more than one version and loads the tracks of the chosen one', async () => {
    const versions = [
      { id: 'v1', isDefault: true, width: 1920, height: 1080, runtimeTicks: 300_000_000 },
      { id: 'v2', isDefault: false, width: null, height: null, runtimeTicks: null },
    ];
    const { calls } = renderPicker((call) => {
      if (!route(call, 'GET', tracksPath)) return undefined;
      if (call.query.get('mediaVersionId') === 'v2')
        return json(twoTracks({ versions, mediaVersionId: 'v2', tracks: [{ index: 3, language: 'fr', title: null, channels: null, codec: null, isDefault: true }], ruleIndex: 3 }));
      return json(twoTracks({ versions }));
    });
    const select = await screen.findByLabelText<HTMLSelectElement>('Version');
    expect([...select.options].map((o) => ({ value: o.value, text: o.textContent }))).toEqual([
      { value: 'v1', text: 'Version 1 · 1920x1080 · 0:30 · Default' },
      { value: 'v2', text: 'Version 2' },
    ]);
    fireEvent.change(select, { target: { value: 'v2' } });
    await screen.findByRole('radio', { name: /^French/ });
    expect(radios()).toEqual([
      { label: 'Channel rule (French)', checked: true },
      { label: 'French (channel rule)', checked: false },
    ]);
    expect(calls.filter((c) => c.method === 'GET').map((c) => c.query.get('mediaVersionId'))).toEqual([null, 'v2']);
    fireEvent.click(screen.getByRole('radio', { name: /^French/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual([{ method: 'PUT', path: tracksPath, body: { streamIndex: 3, mediaVersionId: 'v2' } }]);
    });
  });

  it('an item without audio says so and offers no save', async () => {
    renderPicker((call) => (route(call, 'GET', tracksPath) ? json(twoTracks({ tracks: [], ruleIndex: null })) : undefined));
    expect(await screen.findByText('This title has no audio track.')).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Save audio track' })).toBeNull();
    expect(screen.queryAllByRole('radio')).toEqual([]);
  });

  it('shows the error texts of the track read and of a refused save', async () => {
    renderPicker((call) => (route(call, 'GET', tracksPath) ? problem('item.not_found', 404) : undefined));
    expect((await screen.findByRole('alert')).textContent).toBe('This item does not exist.');
    cleanup();

    renderPicker((call) => {
      if (route(call, 'GET', tracksPath)) return json(twoTracks());
      if (route(call, 'PUT', tracksPath)) return problem('channel.audio_pins_full', 409);
      return undefined;
    });
    fireEvent.click(await screen.findByRole('radio', { name: /^German/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
    const alert = await screen.findByRole('alert');
    expect(alert.textContent).toBe('A channel sets the audio track for at most 1000 titles. Remove another audio track first.');
    expect(within(document.body).queryByText('The audio track is saved.')).toBeNull();
  });
});

describe('versionLabel', () => {
  it('names number, resolution, runtime and the default flag', () => {
    expect(versionLabel({ id: 'v', isDefault: false, width: '1280', height: '720', runtimeTicks: '36000000000' }, 3, t)).toBe('Version 3 · 1280x720 · 1:00:00');
  });
});
