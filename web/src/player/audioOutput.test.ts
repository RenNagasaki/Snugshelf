import { afterEach, describe, expect, it } from 'vitest';
import {
  applyStoredOutput,
  detectChannels,
  forgetOutputChannels,
  listOutputs,
  outputChannels,
  outputMethod,
  refreshOutputChannels,
  saveOutput,
  storageKey,
  storedOutput,
  type AudioContextLike,
  type AudioOutputEnv,
} from './audioOutput';

afterEach(() => {
  forgetOutputChannels();
});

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

/** AudioContext fake: the default output has `defaultChannels`, each sink id its own count; records closes. */
function contexts(defaultChannels: number, sinks: Record<string, number> = {}, options: { sinkSupport?: boolean } = {}) {
  const log = { created: 0, closed: 0, sinks: [] as string[] };
  const create = (): AudioContextLike => {
    log.created += 1;
    let channels = defaultChannels;
    return {
      get destination() {
        return { maxChannelCount: channels };
      },
      ...(options.sinkSupport === false
        ? {}
        : {
            setSinkId: (sinkId: string) => {
              log.sinks.push(sinkId);
              const count = sinks[sinkId];
              if (count === undefined) return Promise.reject(new DOMException('gone', 'NotFoundError'));
              channels = count;
              return Promise.resolve();
            },
          }),
      close: () => {
        log.closed += 1;
        return Promise.resolve();
      },
    };
  };
  return { log, create };
}

const env = (overrides: Partial<AudioOutputEnv> = {}): AudioOutputEnv => ({ sinkSupported: false, airPlaySupported: false, ...overrides });

describe('outputMethod', () => {
  it('prefers the browser picker, else setSinkId with a device list, else nothing', () => {
    const picker = () => Promise.resolve({ deviceId: 'a', label: 'A' });
    const list = () => Promise.resolve([]);
    expect(outputMethod(env({ mediaDevices: { selectAudioOutput: picker, enumerateDevices: list }, sinkSupported: true }))).toBe('select');
    expect(outputMethod(env({ mediaDevices: { enumerateDevices: list }, sinkSupported: true }))).toBe('sink');
    expect(outputMethod(env({ mediaDevices: { enumerateDevices: list }, sinkSupported: false }))).toBeNull();
    expect(outputMethod(env({ sinkSupported: true }))).toBeNull();
    expect(outputMethod(env({ airPlaySupported: true }))).toBeNull();
  });
});

describe('listOutputs', () => {
  it('keeps only labelled audio outputs', async () => {
    const devices = [
      { kind: 'audiooutput', deviceId: 'default', label: 'Default - Speakers' },
      { kind: 'audiooutput', deviceId: 'hp', label: 'Headphones' },
      { kind: 'audiooutput', deviceId: 'x', label: '' },
      { kind: 'audiooutput', deviceId: '', label: 'No id' },
      { kind: 'audioinput', deviceId: 'mic', label: 'Microphone' },
    ];
    const listed = await listOutputs(env({ mediaDevices: { enumerateDevices: () => Promise.resolve(devices) } }));
    expect(listed).toEqual([
      { deviceId: 'default', label: 'Default - Speakers' },
      { deviceId: 'hp', label: 'Headphones' },
    ]);
  });

  it('is empty when the browser refuses the list', async () => {
    expect(await listOutputs(env({ mediaDevices: { enumerateDevices: () => Promise.reject(new Error('no')) } }))).toEqual([]);
  });
});

describe('stored output', () => {
  it('round-trips a device and forgets the default output', () => {
    const storage = memoryStorage();
    const e = env({ storage });
    saveOutput(e, { deviceId: 'hp', label: 'Headphones' });
    expect(storedOutput(e)).toEqual({ deviceId: 'hp', label: 'Headphones' });
    saveOutput(e, { deviceId: 'default', label: 'Default' });
    expect(storage.values.has(storageKey)).toBe(false);
    saveOutput(e, { deviceId: 'hp', label: 'Headphones' });
    saveOutput(e, null);
    expect(storedOutput(e)).toBeNull();
  });

  it('ignores broken or empty entries', () => {
    expect(storedOutput(env({ storage: memoryStorage({ [storageKey]: '{oops' }) }))).toBeNull();
    expect(storedOutput(env({ storage: memoryStorage({ [storageKey]: '{"deviceId":""}' }) }))).toBeNull();
    expect(storedOutput(env({ storage: memoryStorage({ [storageKey]: '{"deviceId":"hp","label":7}' }) }))).toEqual({ deviceId: 'hp', label: '' });
  });

  it('reapplies the stored output and falls back to the default when it is gone', async () => {
    const storage = memoryStorage({ [storageKey]: JSON.stringify({ deviceId: 'hp', label: 'Headphones' }) });
    const applied: string[] = [];
    const present = { setSinkId: (id: string) => (applied.push(id), Promise.resolve()) };
    expect(await applyStoredOutput(present, env({ storage }))).toBe('hp');
    expect(applied).toEqual(['hp']);

    const gone = { setSinkId: () => Promise.reject(new DOMException('gone', 'NotFoundError')) };
    expect(await applyStoredOutput(gone, env({ storage }))).toBe('');
    expect(storage.values.has(storageKey)).toBe(false);
    expect(await applyStoredOutput(present, env({ storage }))).toBe('');
  });
});

describe('channel detection', () => {
  it('reads the channels of the chosen sink through AudioContext.setSinkId and closes the context', async () => {
    const { log, create } = contexts(2, { surround: 8 });
    expect(await detectChannels(env({ createAudioContext: create }), 'surround')).toBe(8);
    expect(log.sinks).toEqual(['surround']);
    expect(log.closed).toBe(1);
  });

  it('takes the default output without a sink or without AudioContext.setSinkId', async () => {
    const supported = contexts(6, { surround: 8 });
    expect(await detectChannels(env({ createAudioContext: supported.create }), '')).toBe(6);
    expect(supported.log.sinks).toEqual([]);
    const unsupported = contexts(6, {}, { sinkSupport: false });
    expect(await detectChannels(env({ createAudioContext: unsupported.create }), 'surround')).toBe(6);
  });

  it('falls back to stereo for 0, a refused sink, a throwing constructor or no AudioContext', async () => {
    expect(await detectChannels(env({ createAudioContext: contexts(0).create }), '')).toBe(2);
    expect(await detectChannels(env({ createAudioContext: contexts(6).create }), 'gone')).toBe(2);
    expect(
      await detectChannels(
        env({
          createAudioContext: () => {
            throw new Error('blocked');
          },
        }),
        '',
      ),
    ).toBe(2);
    expect(await detectChannels(env(), '')).toBe(2);
  });

  it('outputChannels reads the default output once and then follows the last refresh', async () => {
    const { log, create } = contexts(6, { headphones: 2 });
    const e = env({ createAudioContext: create });
    expect(outputChannels(e)).toBe(6);
    expect(outputChannels(e)).toBe(6);
    expect(log.created).toBe(1);
    expect(await refreshOutputChannels(e, 'headphones')).toBe(2);
    expect(outputChannels(e)).toBe(2);
  });
});
