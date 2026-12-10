import { useId, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useDebounced } from '../../ui/debounce';
import { ErrorText } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { useAudioPins, useClips, useDeleteAudioPin } from '../api';
import { audioTrackLabel, AudioTrackPicker } from '../audio/AudioTrackPicker';
import { useFocusReturn } from '../audio/focusReturn';
import { cardTitle, minSearchLength, useSourceSearch } from './sources';

interface Pick {
  readonly id: string;
  readonly title: string;
}

interface Choice extends Pick {
  readonly kind: 'movie' | 'episode' | 'clip';
}

function ChoiceList({ choices, onPick }: { readonly choices: readonly Choice[]; readonly onPick: (pick: Pick) => void }) {
  const { t } = useTranslation();
  if (choices.length === 0) return null;
  return (
    <ul className="livetv-source-results">
      {choices.map((choice) => (
        <li key={choice.id}>
          <button type="button" className="link" onClick={() => { onPick(choice); }}>
            {t('livetv.schedule.choose', { title: choice.title })}
          </button>
          <span className="hint"> {t(`livetv.audio.kinds.${choice.kind}`)}</span>
        </li>
      ))}
    </ul>
  );
}

/** Mounted only for a search term of at least two characters, so the clip list never loads unfiltered. */
function ClipChoices({ q, onPick }: { readonly q: string; readonly onPick: (pick: Pick) => void }) {
  const clips = useClips({ q });
  if (clips.isError) return <ErrorText error={clips.error} />;
  const choices = (clips.data?.pages ?? []).flatMap((page) => page.items).map((clip): Choice => ({ id: clip.id, title: clip.title, kind: 'clip' }));
  return <ChoiceList choices={choices} onPick={onPick} />;
}

/** One picker over movies and episodes (`GET /search`) and clips (`GET /clips?q=`). */
function ItemPicker({ onPick }: { readonly onPick: (pick: Pick) => void }) {
  const { t } = useTranslation();
  const id = useId();
  const [q, setQ] = useState('');
  const debounced = useDebounced(q, 250).trim();
  const movies = useSourceSearch(debounced, 'movie');
  const episodes = useSourceSearch(debounced, 'episode');
  const searching = debounced.length >= minSearchLength;
  const items = [
    ...(movies.data ?? []).map((card): Choice => ({ id: card.id, title: cardTitle(card), kind: 'movie' })),
    ...(episodes.data ?? []).map((card): Choice => ({ id: card.id, title: cardTitle(card), kind: 'episode' })),
  ];
  return (
    <div className="livetv-source-picker">
      <label htmlFor={id}>{t('livetv.audio.search')}</label>
      <input id={id} type="search" value={q} onChange={(e) => { setQ(e.target.value); }} />
      {!searching ? (
        <p className="hint">{t('livetv.schedule.searchHint')}</p>
      ) : (
        <>
          {movies.isError ? <ErrorText error={movies.error} /> : movies.data === undefined ? <p className="hint">{t('livetv.schedule.loading')}</p> : null}
          <ChoiceList choices={items} onPick={onPick} />
          <ClipChoices q={debounced} onPick={onPick} />
        </>
      )}
    </div>
  );
}

function AddPin({ channelId, onDone }: { readonly channelId: string; readonly onDone: () => void }) {
  const { t } = useTranslation();
  const [item, setItem] = useState<Pick | null>(null);
  return (
    <div className="livetv-audio-add">
      <IconButton icon="cross" className="livetv-audio-close" label={t('livetv.audio.close')} tip="below" tipAlign="end" onClick={onDone} />
      {item === null ? (
        <ItemPicker onPick={setItem} />
      ) : (
        <>
          <p className="livetv-source-title">
            {item.title}{' '}
            <button type="button" className="link" onClick={() => { setItem(null); }}>
              {t('livetv.audio.otherTitle')}
            </button>
          </p>
          <AudioTrackPicker channelId={channelId} itemId={item.id} />
        </>
      )}
    </div>
  );
}

/**
 * Section "Audio tracks" of the schedule editor: the channel's pins with remove, and adding one through an item
 * picker and the track picker. Every change is saved at once, outside the schedule form and its version.
 */
export function AudioPins({ channelId }: { readonly channelId: string }) {
  const { t, i18n } = useTranslation();
  const headingId = useId();
  const pins = useAudioPins(channelId);
  const remove = useDeleteAudioPin();
  const [adding, setAdding] = useState(false);
  const { ref: addButton, arm: armFocus } = useFocusReturn(adding);
  return (
    <section className="livetv-audio-pins" aria-labelledby={headingId}>
      <h2 id={headingId}>{t('livetv.audio.title')}</h2>
      <p className="hint">{t('livetv.audio.lead')}</p>
      {pins.isPending ? (
        <p className="hint">{t('livetv.schedule.loading')}</p>
      ) : pins.isError ? (
        <ErrorText error={pins.error} />
      ) : pins.data.items.length === 0 ? (
        <p className="livetv-empty">{t('livetv.audio.empty')}</p>
      ) : (
        <ul className="livetv-audio-list" aria-label={t('livetv.audio.title')}>
          {pins.data.items.map((pin) => {
            const title = pin.title ?? t('livetv.audio.hiddenItem');
            return (
              <li key={pin.itemId} className="livetv-audio-row">
                <div className="livetv-audio-row-main">
                  <span className="livetv-source-title">{title}</span>
                  <span>{audioTrackLabel({ language: pin.language, title: pin.trackTitle, codec: null, channels: pin.channels }, t, i18n.language)}</span>
                  {pin.matched === false && <p className="livetv-warning">{t('livetv.audio.unmatched')}</p>}
                </div>
                <IconButton
                  icon="cross"
                  label={t('livetv.audio.remove', { title })}
                  tipAlign="end"
                  disabled={remove.isPending}
                  onClick={() => {
                    remove.mutate({ id: channelId, itemId: pin.itemId });
                  }}
                />
              </li>
            );
          })}
        </ul>
      )}
      <ErrorText error={remove.error} />
      {adding ? (
        <AddPin
          channelId={channelId}
          onDone={() => {
            armFocus();
            setAdding(false);
          }}
        />
      ) : (
        <div className="actions">
          <button ref={addButton} type="button" onClick={() => { setAdding(true); }}>
            {t('livetv.audio.add')}
          </button>
        </div>
      )}
    </section>
  );
}
