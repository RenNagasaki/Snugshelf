import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { useEffect, useRef } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { forgetOutputChannels, storageKey, type AudioContextLike, type AudioOutputEnv, type MediaDevicesLike } from './audioOutput';
import { AudioOutputMenu, useAudioOutput, type AudioOutput } from './AudioOutputMenu';

beforeAll(async () => {
  await initI18n(['en']);
});

const sinkCalls: string[] = [];
let sinkFails = false;
const proto = HTMLMediaElement.prototype as unknown as { setSinkId?: (id: string) => Promise<void> };

afterEach(() => {
  cleanup();
  forgetOutputChannels();
  sinkCalls.length = 0;
  sinkFails = false;
  delete proto.setSinkId;
});

function withSinkSupport() {
  proto.setSinkId = (id: string) => {
    sinkCalls.push(id);
    return sinkFails ? Promise.reject(new DOMException('gone', 'NotFoundError')) : Promise.resolve();
  };
}

function memoryStorage(initial: Record<string, string> = {}) {
  const values = new Map(Object.entries(initial));
  return {
    values,
    getItem: (key: string) => values.get(key) ?? null,
    setItem: (key: string, value: string) => {
      values.set(key, value);
    },
    removeItem: (key: string) => {
      values.delete(key);
    },
  };
}

/** Output channels per sink id ('' = default) through a fake AudioContext with `setSinkId`. */
function audioContexts(channels: Record<string, number>): () => AudioContextLike {
  return () => {
    let count = channels[''] ?? 0;
    return {
      get destination() {
        return { maxChannelCount: count };
      },
      setSinkId: (id: string) => {
        count = channels[id] ?? 0;
        return Promise.resolve();
      },
      close: () => Promise.resolve(),
    };
  };
}

class FakeDevices implements MediaDevicesLike {
  listeners: (() => void)[] = [];
  constructor(public devices: { kind: string; deviceId: string; label: string }[]) {}
  enumerateDevices = () => Promise.resolve(this.devices);
  addEventListener = (_type: 'devicechange', listener: () => void) => {
    this.listeners.push(listener);
  };
  removeEventListener = (_type: 'devicechange', listener: () => void) => {
    this.listeners = this.listeners.filter((l) => l !== listener);
  };
  change(devices: { kind: string; deviceId: string; label: string }[]) {
    this.devices = devices;
    for (const listener of this.listeners) listener();
  }
}

const seen: { latest?: AudioOutput } = {};

function Harness({ env, onChanged }: { readonly env: AudioOutputEnv; readonly onChanged: () => Promise<void> }) {
  const video = useRef<HTMLVideoElement>(null);
  const output = useAudioOutput(video, onChanged, env);
  useEffect(() => {
    seen.latest = output;
  });
  return (
    <div>
      <video ref={video} data-testid="video" />
      <AudioOutputMenu output={output} />
    </div>
  );
}

const speakers = { kind: 'audiooutput', deviceId: 'default', label: 'Default - Speakers' };
const headphones = { kind: 'audiooutput', deviceId: 'hp', label: 'Headphones' };
const receiver = { kind: 'audiooutput', deviceId: 'avr', label: 'AV receiver' };

describe('AudioOutputMenu', () => {
  it('renders nothing without any output support', () => {
    const { container } = render(<Harness env={{ sinkSupported: false, airPlaySupported: false }} onChanged={() => Promise.resolve()} />);
    expect(container.querySelector('.player-output')).toBeNull();
    expect(screen.queryByText('Output device')).toBeNull();
  });

  it('renders nothing with setSinkId when the browser hides the device labels', async () => {
    withSinkSupport();
    const devices = new FakeDevices([{ kind: 'audiooutput', deviceId: '', label: '' }]);
    const { container } = render(<Harness env={{ sinkSupported: true, airPlaySupported: false, mediaDevices: devices }} onChanged={() => Promise.resolve()} />);
    await act(async () => {
      await Promise.resolve();
    });
    expect(container.querySelector('.player-output')).toBeNull();
  });

  it('lists labelled outputs, switches the sink, remembers it and decides again with its channels', async () => {
    withSinkSupport();
    const storage = memoryStorage();
    const onChanged = vi.fn(() => Promise.resolve());
    const env: AudioOutputEnv = {
      sinkSupported: true,
      airPlaySupported: false,
      mediaDevices: new FakeDevices([speakers, headphones, receiver]),
      createAudioContext: audioContexts({ '': 2, hp: 2, avr: 8 }),
      storage,
    };
    render(<Harness env={env} onChanged={onChanged} />);
    const select = await screen.findByLabelText('Output device');
    expect([...(select as HTMLSelectElement).options].map((o) => o.textContent)).toEqual(['Default', 'Headphones', 'AV receiver']);

    fireEvent.change(select, { target: { value: 'avr' } });

    await waitFor(() => {
      expect(onChanged).toHaveBeenCalledTimes(1);
    });
    expect(sinkCalls).toEqual(['avr']);
    expect(JSON.parse(storage.values.get(storageKey) ?? 'null')).toEqual({ deviceId: 'avr', label: 'AV receiver' });
    expect(await seen.latest?.channels()).toBe(8);
    expect((select as HTMLSelectElement).value).toBe('avr');
  });

  it('reapplies the stored output before the first decide and drops it when the device is gone', async () => {
    withSinkSupport();
    const storage = memoryStorage({ [storageKey]: JSON.stringify({ deviceId: 'avr', label: 'AV receiver' }) });
    const env: AudioOutputEnv = { sinkSupported: true, airPlaySupported: false, createAudioContext: audioContexts({ '': 2, avr: 6 }), storage };
    render(<Harness env={env} onChanged={() => Promise.resolve()} />);
    expect(await seen.latest?.channels()).toBe(6);
    expect(sinkCalls).toEqual(['avr']);

    cleanup();
    forgetOutputChannels();
    sinkFails = true;
    render(<Harness env={env} onChanged={() => Promise.resolve()} />);
    expect(await seen.latest?.channels()).toBe(2);
    expect(storage.values.has(storageKey)).toBe(false);
  });

  it('goes back to the default output when the chosen device is unplugged', async () => {
    withSinkSupport();
    const storage = memoryStorage({ [storageKey]: JSON.stringify({ deviceId: 'avr', label: 'AV receiver' }) });
    const devices = new FakeDevices([speakers, receiver]);
    const onChanged = vi.fn(() => Promise.resolve());
    render(
      <Harness
        env={{ sinkSupported: true, airPlaySupported: false, mediaDevices: devices, createAudioContext: audioContexts({ '': 2, avr: 8 }), storage }}
        onChanged={onChanged}
      />,
    );
    const select = await screen.findByLabelText('Output device');
    expect((select as HTMLSelectElement).value).toBe('avr');

    act(() => {
      devices.change([speakers]);
    });

    await waitFor(() => {
      expect(onChanged).toHaveBeenCalledTimes(1);
    });
    expect(sinkCalls.at(-1)).toBe('');
    expect(storage.values.has(storageKey)).toBe(false);
    expect(await seen.latest?.channels()).toBe(2);
  });

  it('uses the browser picker where selectAudioOutput exists and ignores a cancelled picker', async () => {
    withSinkSupport();
    const picks: ({ deviceId: string; label: string } | 'closed')[] = ['closed', { deviceId: 'hp', label: 'Headphones' }];
    const asked: unknown[] = [];
    const devices: MediaDevicesLike = {
      selectAudioOutput: (options) => {
        asked.push(options);
        const next = picks.shift();
        return next === 'closed' ? Promise.reject(new DOMException('closed', 'NotAllowedError')) : Promise.resolve(next ?? { deviceId: '', label: '' });
      },
    };
    const onChanged = vi.fn(() => Promise.resolve());
    render(<Harness env={{ sinkSupported: true, airPlaySupported: false, mediaDevices: devices, createAudioContext: audioContexts({ '': 6, hp: 2 }) }} onChanged={onChanged} />);
    expect(screen.getByText('Default')).toBeTruthy();

    fireEvent.click(screen.getByRole('button', { name: 'Choose device' }));
    await act(async () => {
      await Promise.resolve();
    });
    expect(onChanged).not.toHaveBeenCalled();
    expect(screen.queryByRole('alert')).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Choose device' }));
    await waitFor(() => {
      expect(onChanged).toHaveBeenCalledTimes(1);
    });
    expect(screen.getByText('Headphones')).toBeTruthy();
    expect(sinkCalls).toEqual(['hp']);
    expect(await seen.latest?.channels()).toBe(2);
    expect(asked).toEqual([{}, {}]);
  });

  it('shows a message when the sink refuses and keeps playing', async () => {
    withSinkSupport();
    const onChanged = vi.fn(() => Promise.resolve());
    render(<Harness env={{ sinkSupported: true, airPlaySupported: false, mediaDevices: new FakeDevices([speakers, headphones]) }} onChanged={onChanged} />);
    const select = await screen.findByLabelText('Output device');
    sinkFails = true;

    fireEvent.change(select, { target: { value: 'hp' } });

    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'The device could not be selected. Try again or pick another one.');
    expect(onChanged).not.toHaveBeenCalled();
  });

  it('shows the AirPlay button only while a target is available and opens the picker', () => {
    const shown = vi.fn();
    render(<Harness env={{ sinkSupported: false, airPlaySupported: true }} onChanged={() => Promise.resolve()} />);
    const video = screen.getByTestId<HTMLVideoElement & { webkitShowPlaybackTargetPicker?: () => void }>('video');
    video.webkitShowPlaybackTargetPicker = shown;
    expect(screen.queryByRole('button', { name: 'AirPlay' })).toBeNull();

    act(() => {
      video.dispatchEvent(Object.assign(new Event('webkitplaybacktargetavailabilitychanged'), { availability: 'available' }));
    });
    fireEvent.click(screen.getByRole('button', { name: 'AirPlay' }));
    expect(shown).toHaveBeenCalledTimes(1);

    act(() => {
      video.dispatchEvent(Object.assign(new Event('webkitplaybacktargetavailabilitychanged'), { availability: 'not-available' }));
    });
    expect(screen.queryByRole('button', { name: 'AirPlay' })).toBeNull();
  });
});
