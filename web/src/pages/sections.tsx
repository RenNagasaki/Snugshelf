import { useEffect, useId, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { carouselModes, toggleLibrary, useHomeCarouselChoice } from '../browse/carouselChoice';
import { featuredKey } from '../browse/home';
import { knownShelves, moveShelf, positionOf, switchShelf, useHomeShelves, type ShelfKey } from '../browse/shelves';
import { PageHeader, Switch } from '../ui/blocks';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useMe } from '../ui/me';
import '../browse/browse.css';
import '../ui/media.css';

/**
 * Selection of the carousel (D152): newest or random, for random the shelves it draws from. Saved on the server for
 * every device, so it stays editable while the carousel is hidden here.
 */
function CarouselChoiceFields({ hiddenHere }: { readonly hiddenHere: boolean }) {
  const { t } = useTranslation();
  const carousel = useHomeCarouselChoice();
  const name = useId();
  const hintId = useId();
  const { choice, shelves } = carousel;
  const selectable = shelves?.map((l) => l.id) ?? [];
  return (
    <div className="carousel-choice">
      {hiddenHere && <p className="hint">{t('sections.carousel.hiddenHere')}</p>}
      <fieldset disabled={!carousel.loaded}>
        <legend>{t('sections.carousel.mode')}</legend>
        {carouselModes.map((mode) => (
          <label key={mode} className="choice">
            <input
              type="radio"
              name={name}
              value={mode}
              checked={choice.mode === mode}
              onChange={() => {
                carousel.save({ mode, libraryIds: choice.libraryIds.filter((id) => shelves === undefined || selectable.includes(id)) });
              }}
            />
            {t(`sections.carousel.${mode}`)}
          </label>
        ))}
      </fieldset>
      {choice.mode === 'random' && shelves !== undefined && (
        <fieldset aria-describedby={shelves.length === 0 ? undefined : hintId}>
          <legend>{t('sections.carousel.shelves')}</legend>
          {shelves.length === 0 ? (
            <p className="hint">{t('sections.carousel.noShelves')}</p>
          ) : (
            <>
              <p id={hintId} className="hint">
                {t('sections.carousel.shelvesHint')}
              </p>
              {shelves.map((library) => (
                <label key={library.id} className="choice">
                  <input
                    type="checkbox"
                    checked={choice.libraryIds.includes(library.id)}
                    onChange={(e) => {
                      carousel.save(toggleLibrary(choice, library.id, e.target.checked, selectable));
                    }}
                  />
                  {library.name}
                </label>
              ))}
            </>
          )}
        </fieldset>
      )}
      <ErrorText error={carousel.error} />
    </div>
  );
}

type Direction = 'up' | 'down';

/**
 * Fächer (D129): jede Person schaltet die Fächer ihrer Startseite an oder aus und ordnet sie, gespeichert auf dem Server
 * für alle Geräte (`GET`/`PUT /users/me/home-shelves`), ebenso die Auswahl des Karussells (neueste oder zufällig, D152).
 */
export function SectionsPage() {
  const { t } = useTranslation();
  const me = useMe();
  const appearance = useAppearance();
  const own = useHomeShelves(me.data?.id);
  const heroAllowed = appearance.data?.homeHero ?? readCachedAppearance().homeHero;
  const list = useRef<HTMLOListElement>(null);
  const [moved, setMoved] = useState<{ readonly key: ShelfKey; readonly direction: Direction } | null>(null);
  const [announcement, setAnnouncement] = useState('');
  const ready = own.shelves !== undefined;
  const rows = knownShelves(own.shelves ?? []);
  useEffect(() => {
    if (moved === null) return;
    // The moved row's button keeps the focus; at either end the other one takes it, as a disabled button cannot.
    const row = list.current?.querySelector(`[data-shelf="${moved.key}"]`);
    const same = row?.querySelector<HTMLButtonElement>(`[data-control="${moved.direction}"]`);
    const other = row?.querySelector<HTMLButtonElement>(`[data-control="${moved.direction === 'up' ? 'down' : 'up'}"]`);
    (same?.disabled === false ? same : other)?.focus();
  }, [moved]);
  const move = (key: ShelfKey, direction: Direction) => {
    const next = moveShelf(own.shelves ?? [], key, direction === 'up' ? -1 : 1);
    own.save(next);
    const label = t(`sections.items.${key}.label`);
    setAnnouncement(t('sections.position', { label, position: positionOf(next, key), count: rows.length }));
    setMoved({ key, direction });
  };
  return (
    <>
      <PageHeader title={t('sections.title')} lead={t('sections.lead')} />
      <ErrorText error={own.error} />
      <ol ref={list} className="sections">
        {rows.map((shelf, index) => {
          const key = shelf.key;
          const label = t(`sections.items.${key}.label`);
          const blocked = key === featuredKey && !heroAllowed;
          const on = !blocked && shelf.on;
          return (
            <li key={key} className="card" data-shelf={key}>
              <div className="section-head">
                <Switch
                  label={label}
                  hint={blocked ? t('sections.heroOff') : t(`sections.items.${key}.hint`)}
                  checked={on}
                  disabled={blocked || !ready}
                  onChange={(next) => {
                    own.save(switchShelf(own.shelves ?? [], key, next));
                  }}
                />
                <div className="section-move">
                  <IconButton
                    icon="up"
                    size={16}
                    data-control="up"
                    label={t('sections.moveUp', { label })}
                    tipAlign="end"
                    disabled={!ready || index === 0}
                    onClick={() => {
                      move(key, 'up');
                    }}
                  />
                  <IconButton
                    icon="down"
                    size={16}
                    data-control="down"
                    label={t('sections.moveDown', { label })}
                    tipAlign="end"
                    disabled={!ready || index === rows.length - 1}
                    onClick={() => {
                      move(key, 'down');
                    }}
                  />
                </div>
              </div>
              {key === featuredKey && <CarouselChoiceFields hiddenHere={!on} />}
            </li>
          );
        })}
      </ol>
      <p className="sr-only" role="status">
        {announcement}
      </p>
    </>
  );
}
