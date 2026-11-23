import { useQuery } from '@tanstack/react-query';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';

export interface LanguageOption {
  /** ISO 639-2/B wie in `MediaStream.Language` und den Präferenzen. */
  readonly code: string;
  readonly name: string;
}

/** Name einer Sprache (BCP 47) in der Sprache der Oberfläche, sonst der Code selbst. */
export function languageName(bcp47: string, uiLanguage: string): string {
  try {
    return new Intl.DisplayNames([uiLanguage], { type: 'language' }).of(bcp47) ?? bcp47;
  } catch {
    return bcp47;
  }
}

/**
 * Sprachliste aus `GET /playback/languages` (Schlüssel `['playback','languages']`, wie `/account`) mit Namen über
 * `Intl.DisplayNames`, sortiert nach Namen. `pages/account.tsx` hat noch eine eigene Kopie (Nachzug: darauf umstellen).
 */
export function useLanguageOptions(): readonly LanguageOption[] {
  const { api } = useServices();
  const { i18n } = useTranslation();
  const languages = useQuery({
    queryKey: ['playback', 'languages'],
    queryFn: async () => unwrap(await api.GET('/api/v1/playback/languages')),
    staleTime: Infinity,
  });
  return useMemo(
    () =>
      (languages.data ?? [])
        .map((l) => ({ code: l.code, name: languageName(l.bcp47, i18n.language) }))
        .sort((a, b) => a.name.localeCompare(b.name, i18n.language)),
    [languages.data, i18n.language],
  );
}

/** Auswahl einer Sprache mit einem ersten Eintrag für „leer“ (`''` = `null` in der API). */
export function LanguageSelect({
  id,
  label,
  emptyLabel,
  value,
  onChange,
}: {
  readonly id: string;
  readonly label: string;
  readonly emptyLabel: string;
  readonly value: string;
  readonly onChange: (value: string) => void;
}) {
  const languages = useLanguageOptions();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select
        id={id}
        value={value}
        onChange={(e) => {
          onChange(e.target.value);
        }}
      >
        <option value="">{emptyLabel}</option>
        {languages.map((l) => (
          <option key={l.code} value={l.code}>
            {l.name}
          </option>
        ))}
      </select>
    </div>
  );
}
