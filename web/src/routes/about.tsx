import { createRoute, Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { AboutPage } from '../pages/about';
import type { ItemSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

/** Bereich `about`: Version, Lizenz, Drittsoftware (Texte `locales/<sprache>/about.json`). */
const aboutRoute = createRoute({ getParentRoute: () => rootRoute, path: '/about', component: AboutPage });

export const routes = [aboutRoute] as const;

export const nav: readonly NavEntry[] = [
  {
    order: 90,
    group: 'account',
    visible: 'always',
    Link: function AboutLink() {
      const { t } = useTranslation();
      return <Link to="/about">{t('nav.about')}</Link>;
    },
  },
];

export const slots: ItemSlots = {};
