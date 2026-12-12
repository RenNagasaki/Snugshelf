/**
 * Audio output device and its channel count (PLAYBACK "Output device and downmix", D155): the device comes from
 * `selectAudioOutput` (the browser's own picker) where present, else from labelled `enumerateDevices` outputs applied by
 * `setSinkId`; Safari offers AirPlay through its own picker instead. The channel count of the chosen output
 * (`AudioContext.destination.maxChannelCount`, with `AudioContext.setSinkId` where supported) feeds the device profile,
 * unknown or 0 counts as stereo. Everything browser-specific goes through `AudioOutputEnv`, so tests replace it.
 */

export interface OutputDevice {
  readonly deviceId: string;
  readonly label: string;
}

interface DeviceEntry {
  readonly kind: string;
  readonly deviceId: string;
  readonly label: string;
}

export interface MediaDevicesLike {
  readonly selectAudioOutput?: (options?: { deviceId?: string }) => Promise<OutputDevice>;
  readonly enumerateDevices?: () => Promise<readonly DeviceEntry[]>;
  readonly addEventListener?: (type: 'devicechange', listener: () => void) => void;
  readonly removeEventListener?: (type: 'devicechange', listener: () => void) => void;
}

export interface AudioContextLike {
  readonly destination: { readonly maxChannelCount: number };
  readonly setSinkId?: (sinkId: string) => Promise<void>;
  readonly close: () => Promise<void>;
}

export interface AudioOutputEnv {
  readonly mediaDevices?: MediaDevicesLike;
  /** `HTMLMediaElement.prototype.setSinkId` exists. */
  readonly sinkSupported: boolean;
  /** `WebKitPlaybackTargetAvailabilityEvent` exists (Safari, AirPlay). */
  readonly airPlaySupported: boolean;
  readonly createAudioContext?: () => AudioContextLike;
  readonly storage?: Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;
}

/** A media element that can switch its output (`setSinkId`) or show the AirPlay picker. */
export interface SinkElement {
  readonly setSinkId?: (sinkId: string) => Promise<void>;
  readonly webkitShowPlaybackTargetPicker?: () => void;
}

export type OutputMethod = 'select' | 'sink';

export const storageKey = 'snugshelf.player.audioOutput';

/** Stereo, the fallback when the browser cannot report the channels of the output (decision (d)). */
export const fallbackChannels = 2;

/** The highest channel count `DeviceProfile.Validate` accepts. */
const maxProfileChannels = 32;

type AudioContextCtor = new () => AudioContextLike;

export function browserAudioOutputEnv(): AudioOutputEnv {
  if (typeof window === 'undefined') return { sinkSupported: false, airPlaySupported: false };
  const ctor = (window.AudioContext as AudioContextCtor | undefined) ?? (window as unknown as { webkitAudioContext?: AudioContextCtor }).webkitAudioContext;
  const media = typeof HTMLMediaElement === 'undefined' ? undefined : (HTMLMediaElement.prototype as unknown as SinkElement);
  return {
    ...(typeof navigator.mediaDevices === 'undefined' ? {} : { mediaDevices: navigator.mediaDevices }),
    sinkSupported: typeof media?.setSinkId === 'function',
    airPlaySupported: 'WebKitPlaybackTargetAvailabilityEvent' in window,
    ...(ctor === undefined ? {} : { createAudioContext: () => new ctor() }),
    ...(typeof localStorage === 'undefined' ? {} : { storage: localStorage }),
  };
}

/** How this browser chooses an output: its own picker, a list for `setSinkId`, or not at all (AirPlay aside). */
export function outputMethod(env: AudioOutputEnv): OutputMethod | null {
  if (typeof env.mediaDevices?.selectAudioOutput === 'function') return 'select';
  if (env.sinkSupported && typeof env.mediaDevices?.enumerateDevices === 'function') return 'sink';
  return null;
}

/** Audio outputs with a label; without the permission browsers hide labels, then the list is empty. */
export async function listOutputs(env: AudioOutputEnv): Promise<OutputDevice[]> {
  const entries = await env.mediaDevices?.enumerateDevices?.().catch(() => []) ?? [];
  return entries
    .filter((d) => d.kind === 'audiooutput' && d.deviceId !== '' && d.label !== '')
    .map((d) => ({ deviceId: d.deviceId, label: d.label }));
}

export function storedOutput(env: AudioOutputEnv): OutputDevice | null {
  const raw = env.storage?.getItem(storageKey) ?? null;
  if (raw === null) return null;
  try {
    const parsed = JSON.parse(raw) as Partial<OutputDevice>;
    return typeof parsed.deviceId === 'string' && parsed.deviceId !== '' ? { deviceId: parsed.deviceId, label: typeof parsed.label === 'string' ? parsed.label : '' } : null;
  } catch {
    return null;
  }
}

/** Remembers the output per browser; `null` (the default output) forgets it. */
export function saveOutput(env: AudioOutputEnv, device: OutputDevice | null): void {
  if (device === null || device.deviceId === '' || device.deviceId === 'default') env.storage?.removeItem(storageKey);
  else env.storage?.setItem(storageKey, JSON.stringify(device));
}

const usable = (count: number) => (Number.isFinite(count) && count > 0 ? Math.min(Math.floor(count), maxProfileChannels) : fallbackChannels);

/** Channels of the default output, read synchronously (a fresh `AudioContext` knows them at once). */
function readDefaultChannels(env: AudioOutputEnv): number {
  try {
    const context = env.createAudioContext?.();
    if (context === undefined) return fallbackChannels;
    const count = context.destination.maxChannelCount;
    void context.close().catch(() => undefined);
    return usable(count);
  } catch {
    return fallbackChannels;
  }
}

/** Channels of an output; a sink only counts where `AudioContext.setSinkId` exists, else the default output's. */
export async function detectChannels(env: AudioOutputEnv, sinkId: string): Promise<number> {
  let context: AudioContextLike | undefined;
  try {
    context = env.createAudioContext?.();
    if (context === undefined) return fallbackChannels;
    if (sinkId !== '' && typeof context.setSinkId === 'function') await context.setSinkId(sinkId);
    return usable(context.destination.maxChannelCount);
  } catch {
    return fallbackChannels;
  } finally {
    void context?.close().catch(() => undefined);
  }
}

let known: number | null = null;

/**
 * Channel count for the device profile: the last detected one, else the default output's (read once). The Live TV
 * engines call `detectDeviceProfile()` without waiting, so this stays synchronous.
 */
export function outputChannels(env: AudioOutputEnv = browserAudioOutputEnv()): number {
  known ??= readDefaultChannels(env);
  return known;
}

/** Detects the channels of `sinkId` and remembers them for `outputChannels`. */
export async function refreshOutputChannels(env: AudioOutputEnv, sinkId: string): Promise<number> {
  const channels = await detectChannels(env, sinkId);
  known = channels;
  return channels;
}

/** Forgets the remembered channel count (tests). */
export function forgetOutputChannels(): void {
  known = null;
}

/**
 * Puts a media element on the remembered output. A device that is gone (`setSinkId` refuses) is forgotten and the
 * element stays on the default output. Resolves to the sink in use (`''` = default).
 */
export async function applyStoredOutput(element: SinkElement, env: AudioOutputEnv = browserAudioOutputEnv()): Promise<string> {
  const stored = storedOutput(env);
  if (stored === null || typeof element.setSinkId !== 'function') return '';
  try {
    await element.setSinkId(stored.deviceId);
    return stored.deviceId;
  } catch {
    saveOutput(env, null);
    return '';
  }
}
