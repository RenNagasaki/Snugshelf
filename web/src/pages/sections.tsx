import { useTranslation } from 'react-i18next';
import { featuredKey } from '../browse/home';
import { isShelfOn, shelfKeys, useShelves } from '../browse/shelves';
import { PageHeader, Switch } from '../ui/blocks';
import { readCachedAppearance, useAppearance } from '../ui/appearance';
import { useMe } from '../ui/me';
import '../browse/browse.css';

/** Fächer (D129): jede Person schaltet die Fächer ihrer Startseite an oder aus, gemerkt im Browser. */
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
          return (
            <li key={key} className="card">
              <Switch
                label={t(`sections.items.${key}.label`)}
                hint={blocked ? t('sections.heroOff') : t(`sections.items.${key}.hint`)}
                checked={!blocked && isShelfOn(shelves.choice, key)}
                disabled={blocked || me.data === undefined}
                onChange={(on) => {
                  shelves.set(key, on);
                }}
              />
            </li>
          );
        })}
      </ul>
    </>
  );
}
