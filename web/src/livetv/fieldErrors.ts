import { problemExtension } from '../api/problem';

/** Field path of a problem's `field` extension (for example `blocks[0].entries[1].count`), otherwise `null`. */
export function fieldOf(error: unknown): string | null {
  const field = problemExtension(error, 'field');
  return typeof field === 'string' && field !== '' ? field : null;
}

/** The error when it names exactly `path`, so the input with that path shows it; otherwise `null`. */
export function errorAt(error: unknown, path: string): unknown {
  return fieldOf(error) === path ? error : null;
}
