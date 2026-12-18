import type { ItemSlotTitle } from '../item/slots';
import type { RecommendTarget, SendResult } from './api';

/** Server limits (`ItemReview.MaxTextLength`, `Recommendation.MaxNoteLength`), counted after trimming. */
export const maxReviewLength = 4000;
export const maxNoteLength = 500;

/** The author's rating (0 to 100) as whole stars of 5, `null` without a rating. */
export function reviewStars(rating: number | string | null): number | null {
  if (rating === null) return null;
  return Math.min(5, Math.max(0, Math.round(Number(rating) / 20)));
}

/** What the recommend button sends: the library item when there is one, else the Discover title; `null` = not recommendable. */
export function recommendTarget(title: ItemSlotTitle): RecommendTarget | null {
  if ((title.kind !== 'movie' && title.kind !== 'show') || title.catalogueId === undefined || title.catalogueId === '') return null;
  return title.itemId === undefined ? { kind: title.kind, catalogueId: title.catalogueId } : { itemId: title.itemId };
}

/** Text key of one per-recipient result of `POST /recommendations`. */
export function resultKey(result: SendResult): string {
  switch (result.code) {
    case null:
      return 'social.recommend.result.sent';
    case 'recommendation.duplicate':
      return 'social.recommend.result.duplicate';
    case 'recommendation.recipient_invalid':
      return 'social.recommend.result.invalid';
    default:
      return 'social.recommend.result.failed';
  }
}
