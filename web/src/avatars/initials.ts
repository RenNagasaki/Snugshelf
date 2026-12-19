import { graphemes } from '../ui/format';

/** Zwei Buchstaben aus dem Anzeigenamen, für den runden Profil-Knopf. */
export function initials(name: string): string {
  const words = name.trim().split(/\s+/).filter((w) => w !== '');
  const first = graphemes(words.at(0) ?? '');
  const last = graphemes(words.at(-1) ?? '');
  const letters = words.length > 1 ? [first[0] ?? '', last[0] ?? ''] : first.slice(0, 2);
  return letters.join('').toLocaleUpperCase();
}
