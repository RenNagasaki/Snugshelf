import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorText } from '../ui/forms';
import type { MaxQuality } from './quality';
import { usePendingChange } from './TrackMenu';

/**
 * Qualitätswahl im Player (ROADMAP M5 „Player-Vorlage“): gilt nur für diese Wiedergabe, der Standard bleibt unter
 * Einstellungen (`PlaybackPrefs.maxQuality`). Ein Wechsel ruft `decide` mit `sessionId` (über `onChange`), scheitert
 * er, läuft die Wiedergabe in der alten Qualität weiter.
 */
export function QualityMenu({
  qualities,
  value,
  onChange,
}: {
  readonly qualities: readonly MaxQuality[];
  readonly value: MaxQuality;
  readonly onChange: (quality: MaxQuality) => Promise<void>;
}) {
  const { t } = useTranslation();
  const id = useId();
  const { error, busy, change } = usePendingChange(onChange);
  return (
    <div className="player-quality">
      <div className="field">
        <label htmlFor={`${id}-quality`}>{t('player.quality.label')}</label>
        <select
          id={`${id}-quality`}
          disabled={busy}
          value={value}
          onChange={(e) => {
            change(e.target.value as MaxQuality);
          }}
        >
          {qualities.map((q) => (
            <option key={q} value={q}>
              {t(`player.quality.levels.${q}`)}
            </option>
          ))}
        </select>
      </div>
      <p className="hint">{t('player.quality.hint')}</p>
      <ErrorText error={error} />
    </div>
  );
}
