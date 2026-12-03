import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { isFillerOnly, type ProgramView } from '../model';
import { formatTime } from '../time';

const nameMarker = '\u0000';

/**
 * Visually hidden text; its outer spaces stay plain text nodes, because accessible name computation trims the text
 * of each element (the name would read "WatchOne").
 */
function Hidden({ text }: { readonly text: string }) {
  const trimmed = text.trim();
  if (trimmed === '') return text === '' ? null : <>{' '}</>;
  return (
    <>
      {text.startsWith(trimmed) ? null : ' '}
      <span className="sr-only">{trimmed}</span>
      {text.endsWith(trimmed) ? null : ' '}
    </>
  );
}

/**
 * Link to the player of a channel: the visible text is the channel name, the accessible name the full "Watch <name>"
 * (the words around the name are visually hidden, so visible text and name never disagree).
 */
export function WatchLink({ id, name, className }: { readonly id: string; readonly name: string; readonly className?: string }) {
  const { t } = useTranslation();
  const [before = '', after = ''] = t('livetv.watch', { name: nameMarker }).split(nameMarker);
  return (
    <Link to="/livetv/$id" params={{ id }} className={className}>
      <Hidden text={before} />
      {name}
      <Hidden text={after} />
    </Link>
  );
}

/** Title of a program; an item-less padding group reads as filler. */
export function useProgramTitle(): (program: Pick<ProgramView, 'itemId' | 'role' | 'title'>) => string {
  const { t } = useTranslation();
  return (program) => (isFillerOnly(program) || program.title === '' ? t('livetv.filler') : program.title);
}

/** "<title>, <start> to <end>": the comma is only for screen readers, title and times are separate lines. */
export function ProgramText({ program, timeZone }: { readonly program: ProgramView; readonly timeZone?: string | undefined }) {
  const { t, i18n } = useTranslation();
  const title = useProgramTitle();
  return (
    <>
      <span className="livetv-program-title">{title(program)}</span>
      <Hidden text=", " />
      <span className="livetv-program-times">
        {t('livetv.times', { start: formatTime(program.startsAt, i18n.language, timeZone), end: formatTime(program.endsAt, i18n.language, timeZone) })}
      </span>
    </>
  );
}
