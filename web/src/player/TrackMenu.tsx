import { useId, useState } from 'react';
import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import type { components } from '../api/schema.gen';
import { ErrorText } from '../ui/forms';
import { languageName } from './languages';
import type { DecideInput, DecideResponse } from './playbackMachine';

type TrackOption = components['schemas']['TrackOption'];
export type TrackChange = Pick<DecideInput, 'audioStreamId' | 'subtitleStreamId' | 'subtitleOff'>;

const off = 'off';

/** Anzeigename einer Spur: Sprache, Titel, Codec mit Kanälen, „erzwungen“, bei Bild-Untertiteln „wird eingebrannt“. */
export function trackLabel(track: TrackOption, t: TFunction, uiLanguage: string): string {
  const parts = [track.language == null || track.language === '' ? t('player.tracks.unknownLanguage') : languageName(track.language, uiLanguage)];
  if (track.title != null && track.title !== '') parts.push(track.title);
  if (track.codec != null && track.codec !== '') parts.push(track.channels == null ? track.codec : `${track.codec} ${String(track.channels)}ch`);
  if (track.forced) parts.push(t('player.tracks.forced'));
  if (track.image) parts.push(t('player.tracks.burnedIn'));
  return parts.join(' · ');
}

/** Ein Wechsel über `decide` (Spur, Qualität): sperrt die Auswahl, solange er läuft, und hält seinen Fehler fest. */
export function usePendingChange<T>(onChange: (value: T) => Promise<void>) {
  const [error, setError] = useState<unknown>(null);
  const [busy, setBusy] = useState(false);
  const change = (value: T) => {
    setError(null);
    setBusy(true);
    onChange(value)
      .catch((e: unknown) => {
        setError(e);
      })
      .finally(() => {
        setBusy(false);
      });
  };
  return { error, busy, change };
}

/**
 * Spurwechsel (D84): Auswahl nur aus `decide` (`audioTracks`, `subtitleTracks`, gewählte Spuren, `subtitleBurned`). Ein
 * Wechsel ruft `decide` mit `sessionId` (über `onChange`), ein 429 lässt die Wiedergabe im alten Modus laufen.
 */
export function TrackMenu({ decision, onChange }: { readonly decision: DecideResponse; readonly onChange: (change: TrackChange) => Promise<void> }) {
  const { t, i18n } = useTranslation();
  const id = useId();
  const { error, busy, change } = usePendingChange(onChange);
  const subtitle = decision.subtitleTracks.find((s) => s.streamId === decision.subtitleStreamId);

  return (
    <div className="player-tracks">
      {decision.audioTracks.length > 1 && (
        <div className="field">
          <label htmlFor={`${id}-audio`}>{t('player.tracks.audio')}</label>
          <select
            id={`${id}-audio`}
            disabled={busy}
            value={decision.audioStreamId ?? ''}
            onChange={(e) => {
              change({ audioStreamId: e.target.value });
            }}
          >
            {decision.audioStreamId === null && <option value="">{t('player.tracks.automatic')}</option>}
            {decision.audioTracks.map((track) => (
              <option key={track.streamId} value={track.streamId}>
                {trackLabel(track, t, i18n.language)}
              </option>
            ))}
          </select>
        </div>
      )}
      {decision.subtitleTracks.length > 0 && (
        <div className="field">
          <label htmlFor={`${id}-subtitle`}>{t('player.tracks.subtitles')}</label>
          <select
            id={`${id}-subtitle`}
            disabled={busy}
            value={decision.subtitleStreamId ?? off}
            onChange={(e) => {
              change(e.target.value === off ? { subtitleOff: true } : { subtitleStreamId: e.target.value });
            }}
          >
            <option value={off}>{t('player.tracks.off')}</option>
            {decision.subtitleTracks.map((track) => (
              <option key={track.streamId} value={track.streamId}>
                {trackLabel(track, t, i18n.language)}
              </option>
            ))}
          </select>
        </div>
      )}
      {(decision.subtitleBurned || subtitle?.image === true) && <p className="hint">{t('player.tracks.burnHint')}</p>}
      <ErrorText error={error} />
    </div>
  );
}
