import { useCallback, useEffect, useId, useMemo, useRef, useState, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import {
  applyStoredOutput,
  browserAudioOutputEnv,
  listOutputs,
  outputMethod,
  refreshOutputChannels,
  saveOutput,
  storedOutput,
  type AudioOutputEnv,
  type OutputDevice,
  type OutputMethod,
  type SinkElement,
} from './audioOutput';
import { IconButton } from '../ui/IconButton';

export interface AudioOutput {
  readonly method: OutputMethod | null;
  /** Labelled outputs for `setSinkId` (method `sink`). */
  readonly outputs: readonly OutputDevice[];
  /** The chosen output, `null` = the default one. */
  readonly current: OutputDevice | null;
  readonly airPlay: boolean;
  /** Channels of the output in use for the next `decide`. */
  readonly channels: () => Promise<number>;
  readonly choose: (device: OutputDevice | null) => Promise<void>;
  /** The browser's own picker (`selectAudioOutput`). */
  readonly pick: () => Promise<void>;
  readonly showAirPlay: () => void;
}

/** A user who closes the browser's picker without a choice is no error. */
const cancelled = (error: unknown) => error instanceof DOMException && (error.name === 'NotAllowedError' || error.name === 'AbortError');

/**
 * Output device of one `<video>` (D155): reapplies the remembered output (default when it is gone), lists labelled outputs,
 * follows `devicechange` and AirPlay availability. A change sets the sink, remembers it per browser, detects its channels
 * and then calls `onChanged`, which decides again at the current position.
 */
export function useAudioOutput(videoRef: RefObject<HTMLVideoElement | null>, onChanged: () => Promise<void>, env?: AudioOutputEnv): AudioOutput {
  const environment = useMemo(() => env ?? browserAudioOutputEnv(), [env]);
  const method = outputMethod(environment);
  const [outputs, setOutputs] = useState<readonly OutputDevice[]>([]);
  const [current, setCurrent] = useState<OutputDevice | null>(() => storedOutput(environment));
  const [airPlay, setAirPlay] = useState(false);
  const channelsRef = useRef<Promise<number> | null>(null);
  const currentRef = useRef(current);
  const changedRef = useRef(onChanged);

  useEffect(() => {
    changedRef.current = onChanged;
    currentRef.current = current;
  });

  const channels = useCallback(() => {
    channelsRef.current ??= (async () => {
      const video = videoRef.current;
      const sink = video === null ? '' : await applyStoredOutput(video, environment);
      if (sink === '') setCurrent(null);
      return refreshOutputChannels(environment, sink);
    })();
    return channelsRef.current;
  }, [videoRef, environment]);

  const choose = useCallback(
    async (device: OutputDevice | null) => {
      const video = videoRef.current;
      const sinkId = device?.deviceId ?? '';
      if (typeof video?.setSinkId === 'function') await video.setSinkId(sinkId);
      saveOutput(environment, device);
      setCurrent(device);
      channelsRef.current = refreshOutputChannels(environment, sinkId);
      await channelsRef.current;
      await changedRef.current();
    },
    [videoRef, environment],
  );

  const pick = useCallback(async () => {
    const select = environment.mediaDevices?.selectAudioOutput;
    if (select === undefined) return;
    let device: OutputDevice;
    try {
      const chosen = currentRef.current;
      device = await select.call(environment.mediaDevices, chosen === null ? {} : { deviceId: chosen.deviceId });
    } catch (error) {
      if (cancelled(error)) return;
      throw error;
    }
    await choose({ deviceId: device.deviceId, label: device.label });
  }, [environment, choose]);

  const showAirPlay = useCallback(() => {
    const video: SinkElement | null = videoRef.current;
    video?.webkitShowPlaybackTargetPicker?.();
  }, [videoRef]);

  useEffect(() => {
    const devices = environment.mediaDevices;
    if (method === null || devices === undefined) return;
    let active = true;
    const refresh = async () => {
      const listed = await listOutputs(environment);
      if (!active) return;
      setOutputs(listed);
      const chosen = currentRef.current;
      // Unplugged: back to the default output and decide again for its channels.
      if (chosen !== null && listed.length > 0 && !listed.some((d) => d.deviceId === chosen.deviceId)) void choose(null).catch(() => undefined);
    };
    const onDeviceChange = () => void refresh();
    void refresh();
    devices.addEventListener?.('devicechange', onDeviceChange);
    return () => {
      active = false;
      devices.removeEventListener?.('devicechange', onDeviceChange);
    };
  }, [environment, method, choose]);

  useEffect(() => {
    const video = videoRef.current;
    if (!environment.airPlaySupported || video === null) return;
    const onAvailability = (event: Event) => {
      setAirPlay((event as Event & { availability?: string }).availability === 'available');
    };
    video.addEventListener('webkitplaybacktargetavailabilitychanged', onAvailability);
    return () => {
      video.removeEventListener('webkitplaybacktargetavailabilitychanged', onAvailability);
    };
  }, [videoRef, environment]);

  return { method, outputs, current, airPlay, channels, choose, pick, showAirPlay };
}

/** Is there anything to choose? Without support the menu shows nothing (D155). */
export function hasOutputChoice(output: AudioOutput): boolean {
  return output.airPlay || output.method === 'select' || (output.method === 'sink' && output.outputs.length > 0);
}

/** Output device control in the "Audio & subtitles" panel of the player. */
export function AudioOutputMenu({ output }: { readonly output: AudioOutput }) {
  const { t } = useTranslation();
  const id = useId();
  const [failed, setFailed] = useState(false);
  const [busy, setBusy] = useState(false);
  if (!hasOutputChoice(output)) return null;
  const run = (change: () => Promise<void>) => {
    setFailed(false);
    setBusy(true);
    change()
      .catch(() => {
        setFailed(true);
      })
      .finally(() => {
        setBusy(false);
      });
  };
  const currentLabel = output.current === null || output.current.label === '' ? t('player.output.default') : output.current.label;
  return (
    <div className="player-output">
      {output.method === 'select' && (
        <div className="field">
          <span id={`${id}-label`}>{t('player.output.label')}</span>
          <p className="player-output-current" aria-labelledby={`${id}-label`}>
            {currentLabel}
          </p>
          <IconButton
            icon="edit"
            label={t('player.output.choose')}
            disabled={busy}
            onClick={() => {
              run(output.pick);
            }}
          />
        </div>
      )}
      {output.method === 'sink' && output.outputs.length > 0 && (
        <div className="field">
          <label htmlFor={`${id}-output`}>{t('player.output.label')}</label>
          <select
            id={`${id}-output`}
            disabled={busy}
            value={output.current?.deviceId ?? ''}
            onChange={(e) => {
              const device = output.outputs.find((d) => d.deviceId === e.target.value) ?? null;
              run(() => output.choose(device));
            }}
          >
            <option value="">{t('player.output.default')}</option>
            {output.outputs
              .filter((d) => d.deviceId !== 'default')
              .map((d) => (
                <option key={d.deviceId} value={d.deviceId}>
                  {d.label}
                </option>
              ))}
          </select>
        </div>
      )}
      {output.airPlay && (
        <IconButton icon="airplay" label={t('player.output.airPlay')} onClick={output.showAirPlay} />
      )}
      <p className="hint">{t('player.output.hint')}</p>
      {failed && (
        <p className="error" role="alert">
          {t('player.output.failed')}
        </p>
      )}
    </div>
  );
}
