import type { TFunction } from 'i18next';
import { isFillerOnly, type ProgramView } from '../livetv/model';

/** Title of a program for the live player: an item-less padding group or an empty title reads as filler. */
export function programTitle(t: TFunction, program: Pick<ProgramView, 'itemId' | 'role' | 'title'>): string {
  return isFillerOnly(program) || program.title === '' ? t('livetv.filler') : program.title;
}
