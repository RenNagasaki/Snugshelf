import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { carouselModes, toggleLibrary, useHomeCarouselChoice } from '../browse/carouselChoice';
import { featuredKey } from '../browse/home';
import { isShelfOn, shelfKeys, useShelves } from '../browse/shelves';
import { PageHeader, Switch } from '../ui/blocks';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { ErrorText } from '../ui/forms';
import { useMe } from '../ui/me';
import '../browse/browse.css';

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

/**
 * Fächer (D129): jede Person schaltet die Fächer ihrer Startseite an oder aus, gemerkt im Browser. Die Auswahl des
 * Karussells (neueste oder zufällig, Regale, D152) liegt dagegen auf dem Server und gilt auf allen Geräten.
 */
export function SectionsPage() {
  const { t } = useTranslation();
  const me = useMe();
  const appearance = useAppearance();
  const shelves = useShelves(me.data?.id);
  const heroAllowed = appearance.data?.homeHero ?? readCachedAppearance().homeHero;
  return (
    <>
      <PageHeader title={t('sections.title')} lead={t('sections.lead')} />
      <ul className="sections">
        {shelfKeys.map((key) => {
          const blocked = key === featuredKey && !heroAllowed;
          const on = !blocked && isShelfOn(shelves.choice, key);
          return (
            <li key={key} className="card">
              <Switch
                label={t(`sections.items.${key}.label`)}
                hint={blocked ? t('sections.heroOff') : t(`sections.items.${key}.hint`)}
                checked={on}
                disabled={blocked || me.data === undefined}
                onChange={(next) => {
                  shelves.set(key, next);
                }}
              />
              {key === featuredKey && <CarouselChoiceFields hiddenHere={!on} />}
            </li>
          );
        })}
      </ul>
    </>
  );
}
