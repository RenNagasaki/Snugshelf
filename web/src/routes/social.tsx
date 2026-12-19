import type { ItemSlots } from '../item/slots';
import { ItemReviews } from '../social/ItemReviews';
import { RecommendButton } from '../social/RecommendButton';
import type { NavEntry } from './root';

/**
 * Area `social` (D155 (f), (g)): reviews (slot `panels` 40) and recommendations (slot `actions` 35) on the detail page;
 * the For you block and the library block are mounted by `browse`. Building blocks in `src/social/`, texts
 * `locales/<language>/social.json`.
 */
export const routes = [] as const;

export const nav: readonly NavEntry[] = [];

export const slots: ItemSlots = {
  actions: [{ order: 35, Component: RecommendButton }],
  panels: [{ order: 40, Component: ItemReviews }],
};
