import type { TFunction } from 'i18next';
import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { formatTicks } from '../../player/time';
import { trackLabel } from '../../player/TrackMenu';
import { ErrorText, Notice } from '../../ui/forms';
import { useAudioTracks, useDeleteAudioPin, usePutAudioPin } from '../api';
import { toInt, type ChannelAudioVersion } from '../model';
import './audio.css';
import { IconButton } from '../../ui/IconButton';

interface AudioTrackFields {
  readonly language: string | null;
  readonly title: string | null;
  readonly codec: string | null;
  readonly channels: number | string | null;
}

/** Label of an audio track like the player's track menu: language, title, codec with channels. */
export function audioTrackLabel(track: AudioTrackFields, t: TFunction, uiLanguage: string): string {
  return trackLabel({ streamId: '', ...track, forced: false, default: false, image: false }, t, uiLanguage);
}

export function versionLabel(version: ChannelAudioVersion, n: number, t: TFunction): string {
  const parts = [t('livetv.audio.versionNumber', { n })];
  const width = toInt(version.width);
  const height = toInt(version.height);
  if (width !== null && height !== null) parts.push(`${String(width)}x${String(height)}`);
  if (version.runtimeTicks !== null) parts.push(formatTicks(version.runtimeTicks));
  if (version.isDefault) parts.push(t('livetv.audio.versionDefault'));
  return parts.join(' · ');
}

const ruleChoice = 'rule';

/**
 * Track choice of one item on a channel: version select (only with more than one version), the embedded audio tracks
 * with the pinned and the rule's track marked, and "Channel rule" (= no pin). Saving sends the PUT or DELETE at once.
 */
export function AudioTrackPicker({ channelId, itemId, onSaved }: { readonly channelId: string; readonly itemId: string; readonly onSaved?: () => void }) {
  const { t, i18n } = useTranslation();
  const id = useId();
  const [versionId, setVersionId] = useState<string | undefined>(undefined);
  const [choice, setChoice] = useState<string | null>(null);
  const [savedNotice, setSavedNotice] = useState(false);
  const tracks = useAudioTracks(channelId, itemId, versionId);
  const put = usePutAudioPin();
  const remove = useDeleteAudioPin();
  const busy = put.isPending || remove.isPending;

  if (tracks.isPending) return <p className="hint">{t('livetv.schedule.loading')}</p>;
  if (tracks.isError) return <ErrorText error={tracks.error} />;
  const data = tracks.data;
  const pinned = toInt(data.pinnedIndex);
  const rule = toInt(data.ruleIndex);
  const selected = choice ?? (pinned === null ? ruleChoice : String(pinned));
  const ruleTrack = data.tracks.find((track) => toInt(track.index) === rule);

  const submit = (e: SyntheticEvent) => {
    e.preventDefault();
    setSavedNotice(false);
    const done = {
      onSuccess: () => {
        setChoice(null);
        setSavedNotice(true);
        onSaved?.();
      },
    };
    put.reset();
    remove.reset();
    if (selected === ruleChoice) remove.mutate({ id: channelId, itemId }, done);
    else put.mutate({ id: channelId, itemId, body: { streamIndex: Number(selected), mediaVersionId: data.mediaVersionId } }, done);
  };

  return (
    <form className="livetv-audio-picker" onSubmit={submit} aria-label={t('livetv.audio.pickerFor', { title: data.title })} noValidate>
      {data.versions.length > 1 && (
        <div className="field">
          <label htmlFor={`${id}-version`}>{t('livetv.audio.version')}</label>
          <select
            id={`${id}-version`}
            value={data.mediaVersionId}
            onChange={(e) => {
              setVersionId(e.target.value);
              setChoice(null);
              setSavedNotice(false);
            }}
          >
            {data.versions.map((version, i) => (
              <option key={version.id} value={version.id}>
                {versionLabel(version, i + 1, t)}
              </option>
            ))}
          </select>
        </div>
      )}
      {data.tracks.length === 0 ? (
        <p className="livetv-empty">{t('livetv.audio.noAudio')}</p>
      ) : (
        <>
          <fieldset className="livetv-audio-tracks">
            <legend>{t('livetv.audio.track')}</legend>
            <label className="livetv-audio-track">
              <input
                type="radio"
                name={`${id}-track`}
                value={ruleChoice}
                checked={selected === ruleChoice}
                onChange={() => {
                  setChoice(ruleChoice);
                  setSavedNotice(false);
                }}
              />
              {ruleTrack === undefined
                ? t('livetv.audio.channelRule')
                : t('livetv.audio.channelRuleTrack', { track: audioTrackLabel(ruleTrack, t, i18n.language) })}
            </label>
            {data.tracks.map((track) => {
              const index = toInt(track.index);
              const marks = [index === pinned ? t('livetv.audio.markPinned') : null, index === rule ? t('livetv.audio.markRule') : null].filter((m) => m !== null);
              return (
                <label key={index} className="livetv-audio-track">
                  <input
                    type="radio"
                    name={`${id}-track`}
                    value={String(index)}
                    checked={selected === String(index)}
                    onChange={() => {
                      setChoice(String(index));
                      setSavedNotice(false);
                    }}
                  />
                  {audioTrackLabel(track, t, i18n.language)}
                  {marks.length > 0 && <span className="livetv-audio-mark"> ({marks.join(', ')})</span>}
                </label>
              );
            })}
          </fieldset>
          <p className="hint">{t('livetv.audio.timing')}</p>
          <ErrorText error={put.error ?? remove.error} />
          {savedNotice && <Notice>{t('livetv.audio.saved')}</Notice>}
          <div className="actions">
            <IconButton icon="save" label={t('livetv.audio.save')} submit disabled={busy} />
          </div>
        </>
      )}
    </form>
  );
}
