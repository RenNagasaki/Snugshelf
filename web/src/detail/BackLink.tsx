import { useRouter } from '@tanstack/react-router';
import type { MouseEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { IconLink } from '../ui/IconButton';
import { previousEntryInApp } from './history';

export type BackTarget = { readonly to: '/library/$id'; readonly libraryId: string } | { readonly to: '/discover' };

/**
 * "Zurück" on a detail page (D155 (9)): history back when the previous entry belongs to the app (search results, a
 * shelf, a person), otherwise a link to `fallback` (the item's library, or Discover). The link keeps a real `href` to the
 * fallback, so a new tab or a click without the history still lands somewhere sensible.
 */
export function BackLink({ fallback }: { readonly fallback: BackTarget }) {
  const { t } = useTranslation();
  const router = useRouter();
  const onClick = (event: MouseEvent<HTMLAnchorElement>) => {
    if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    if (!previousEntryInApp(router.history)) return;
    event.preventDefault();
    router.history.back();
  };
  return fallback.to === '/discover' ? (
    <IconLink to="/discover" className="back-link" icon="back" label={t('item.back')} tipAlign="start" onClick={onClick} />
  ) : (
    <IconLink to="/library/$id" params={{ id: fallback.libraryId }} className="back-link" icon="back" label={t('item.back')} tipAlign="start" onClick={onClick} />
  );
}
