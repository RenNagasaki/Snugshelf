import i18n from 'i18next';
import { initReactI18next } from 'react-i18next';
import { messagesFor } from './resources';

export const supportedLanguages = ['de', 'en'] as const;
export type SupportedLanguage = (typeof supportedLanguages)[number];

export const resources = {
  de: { translation: messagesFor('de') },
  en: { translation: messagesFor('en') },
} as const;

/** Erste unterstützte Sprache aus der Browser-Liste, sonst Englisch. */
export function pickLanguage(preferred: readonly string[]): SupportedLanguage {
  for (const tag of preferred) {
    const base = tag.toLowerCase().split('-')[0];
    const match = supportedLanguages.find((l) => l === base);
    if (match) return match;
  }
  return 'en';
}

export async function initI18n(preferred: readonly string[] = navigator.languages): Promise<typeof i18n> {
  await i18n.use(initReactI18next).init({
    resources,
    lng: pickLanguage(preferred),
    fallbackLng: 'en',
    // Kinds of addon jobs hold a colon (`<addonId>:<name>`), which i18next would take for a namespace.
    nsSeparator: false,
    interpolation: { escapeValue: false },
  });
  return i18n;
}
