import { Link } from '@tanstack/react-router';
import { useEffect, useId, useRef, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ContentActions } from '../social/ContentActions';
import { ConfirmButton } from '../ui/ConfirmButton';
import { useDisclosure } from '../ui/disclosure';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { libraryHome, useHiddenLibraryIds, useLibraries } from '../ui/libraries';
import { Icon, iconPaths, type IconName } from '../ui/icons';
import { useNotificationActions, useNotificationEvents, useNotifications } from './api';
import { badgeText, groupNotifications, relativeTime, type NotificationGroup } from './model';
import './notifications.css';

const kindIcons: Readonly<Record<string, IconName>> = {
  recommendation: 'send',
  'request-available': 'download',
  'episode-on-shelf': 'collection',
  'episode-aired': 'calendar',
  'youtube-video': 'play',
};

const focusable = 'a[href], button:not([disabled]), [tabindex]:not([tabindex="-1"])';

function useGroupText() {
  const { t } = useTranslation();
  return (group: NotificationGroup): string => {
    const { newest, entries } = group;
    const title = newest.title ?? t('notifications.unknownTitle');
    const details = newest.details;
    switch (group.kind) {
      case 'request-available':
        return t(details.quality === '4k' ? 'notifications.text.requestAvailable4k' : 'notifications.text.requestAvailable', { title });
      case 'episode-on-shelf':
        return t('notifications.text.episodeOnShelf', { count: entries.length, show: title, season: details.season, episode: details.episode });
      case 'episode-aired':
        return t('notifications.text.episodeAired', { count: entries.length, show: title, season: details.season, episode: details.episode });
      case 'youtube-video':
        // No title: YouTube could not be asked at read time (quota, relink, network), the entry still counts.
        if (newest.title === null) return t('notifications.text.youtubeVideoGeneric');
        return details.channelTitle ? t('notifications.text.youtubeVideo', { channel: details.channelTitle, title }) : t('notifications.text.other', { title });
      case 'feed-entry':
        return details.sourceTitle ? t('notifications.text.feedEntry', { source: details.sourceTitle, title }) : t('notifications.text.other', { title });
      case 'recommendation': {
        const from = details.fromName ?? t('notifications.unknownSender');
        return details.note
          ? t('notifications.text.recommendationNote', { from, title, note: details.note })
          : t('notifications.text.recommendation', { from, title });
      }
      default:
        // Kinds of addons bring their line in the request language (`text`); an older server sends none.
        return newest.text ?? t('notifications.text.other', { title });
    }
  };
}

function GroupRow({ group, now }: { readonly group: NotificationGroup; readonly now: Date }) {
  const { t, i18n } = useTranslation();
  const text = useGroupText()(group);
  const { markRead, remove } = useNotificationActions();
  const ids = group.entries.map((e) => e.id);
  const unreadIds = group.entries.filter((e) => !e.read).map((e) => e.id);
  const open = () => {
    if (unreadIds.length > 0) markRead.mutate(unreadIds);
  };
  const { link } = group;
  return (
    <li className={group.read ? 'notification-item' : 'notification-item is-unread'}>
      <span className="notification-icon">
        <Icon d={iconPaths[kindIcons[group.kind] ?? 'bell']} size={20} />
      </span>
      <div className="notification-body">
        {!group.read && <span className="sr-only">{t('notifications.unread')}: </span>}
        {link === null ? (
          <span className="notification-text">{text}</span>
        ) : link.to === 'item' ? (
          <Link className="notification-text" to="/item/$id" params={{ id: link.id }} onClick={open}>
            {text}
          </Link>
        ) : link.to === 'library' ? (
          <LibraryTargetLink id={link.id} onClick={open}>
            {text}
          </LibraryTargetLink>
        ) : link.to === 'youtubeVideo' ? (
          <Link className="notification-text" to="/youtube/$libraryId/watch/$videoId" params={{ libraryId: link.libraryId, videoId: link.videoId }} onClick={open}>
            {text}
          </Link>
        ) : (
          <Link className="notification-text" to="/discover/$kind/$catalogueId" params={{ kind: link.kind, catalogueId: link.catalogueId }} onClick={open}>
            {text}
          </Link>
        )}
        <time className="notification-time" dateTime={group.newest.createdAt}>
          {relativeTime(group.newest.createdAt, now, i18n.language)}
        </time>
        <RecommendationActions group={group} />
      </div>
      {!group.read && <IconButton icon="check" label={t('notifications.markRead')} tipAlign="end" disabled={markRead.isPending} onClick={open} />}
      <ConfirmButton
        icon="trash"
        text={t('notifications.delete')}
        confirmLabel={t('notifications.deleteConfirm')}
        busy={remove.isPending}
        tipAlign="end"
        onConfirm={() => {
          remove.mutate(ids);
        }}
      />
    </li>
  );
}

/** Link to a library target: its page or its YouTube feed (`libraryHome`), the library page while the list loads. */
function LibraryTargetLink({ id, onClick, children }: { readonly id: string; readonly onClick: () => void; readonly children: string }) {
  const libraries = useLibraries();
  const library = libraries.data?.find((l) => l.id === id);
  const home = libraryHome({ id, type: library?.type ?? '' });
  return home.to === '/youtube/$libraryId' ? (
    <Link className="notification-text" to={home.to} params={home.params} onClick={onClick}>
      {children}
    </Link>
  ) : (
    <Link className="notification-text" to={home.to} params={home.params} onClick={onClick}>
      {children}
    </Link>
  );
}

/** Report and block on a recommendation from another user (VIEWS.md 8.2); other kinds have no author. */
function RecommendationActions({ group }: { readonly group: NotificationGroup }) {
  const { t } = useTranslation();
  const { recommendationId, fromUserId, fromName } = group.newest.details;
  if (group.kind !== 'recommendation' || recommendationId === undefined || fromUserId === undefined) return null;
  return (
    <ContentActions
      target={{ kind: 'recommendation', id: recommendationId }}
      authorId={fromUserId}
      authorName={fromName ?? t('notifications.unknownSender')}
    />
  );
}

function Panel({ id, onClose }: { readonly id: string; readonly onClose: () => void }) {
  const { t, i18n } = useTranslation();
  const list = useNotifications();
  const { markAllRead, markRead, remove } = useNotificationActions();
  const headingId = useId();
  const panel = useRef<HTMLDivElement>(null);
  const items = list.data?.pages.flatMap((p) => p.items) ?? [];
  const unread = Number(list.data?.pages[0]?.unread ?? 0);
  const hidden = useHiddenLibraryIds();
  const groups = groupNotifications(items, undefined, hidden);
  const now = new Date();
  useEffect(() => {
    panel.current?.focus();
  }, []);
  // A row or button that held the focus can vanish after read or delete; the focus then returns to the panel.
  useEffect(() => {
    if (document.activeElement === document.body) panel.current?.focus();
  }, [list.data]);
  // Focus stays inside the open panel; Escape is handled by the disclosure around it.
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key !== 'Tab' || panel.current === null) return;
    const all = [...panel.current.querySelectorAll<HTMLElement>(focusable)];
    const first = all[0];
    const last = all.at(-1);
    if (first === undefined || last === undefined) {
      event.preventDefault();
      return;
    }
    const active = document.activeElement;
    if (event.shiftKey && (active === first || active === panel.current)) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && active === last) {
      event.preventDefault();
      first.focus();
    }
  };
  return (
    <div id={id} ref={panel} className="notification-panel" role="dialog" aria-labelledby={headingId} tabIndex={-1} onKeyDown={onKeyDown}>
      <div className="notification-head">
        <h2 id={headingId}>{t('notifications.title')}</h2>
        <div className="actions">
          <IconButton icon="checkAll" label={t('notifications.markAllRead')} tip="below" tipAlign="end" disabled={unread === 0 || markAllRead.isPending} onClick={() => { markAllRead.mutate(); }} />
          <IconButton icon="cross" label={t('notifications.close')} tip="below" tipAlign="end" onClick={onClose} />
        </div>
      </div>
      <ErrorText error={list.error ?? markAllRead.error ?? markRead.error ?? remove.error} />
      {list.isPending ? (
        <p className="notification-empty">{t('app.loading')}</p>
      ) : groups.length === 0 ? (
        <p className="notification-empty">{t('notifications.empty')}</p>
      ) : (
        <ul className="notification-list" lang={i18n.language}>
          {groups.map((g) => (
            <GroupRow key={g.key} group={g} now={now} />
          ))}
        </ul>
      )}
      {list.hasNextPage && (
        <div className="notification-more">
          <IconButton icon="chevronDown" label={t('notifications.loadMore')} disabled={list.isFetchingNextPage} onClick={() => void list.fetchNextPage()} />
        </div>
      )}
    </div>
  );
}

/** Notification bell next to the profile menu (D155): unread badge, panel with the own box, live through `notification`. */
export function NotificationBell() {
  const { t } = useTranslation();
  useNotificationEvents();
  const list = useNotifications();
  const unread = Number(list.data?.pages[0]?.unread ?? 0);
  const badge = badgeText(unread);
  const { open, menuId, boxRef, toggleRef, onKeyDown, onToggle, onMenuClick } = useDisclosure();
  const close = () => {
    onToggle();
    toggleRef.current?.focus();
  };
  return (
    <div className="notification-bell" ref={boxRef} onKeyDown={onKeyDown}>
      <IconButton
        ref={toggleRef}
        icon="bell"
        label={unread > 0 ? t('notifications.bellUnread', { count: unread }) : t('notifications.bell')}
        tip="below"
        tipAlign="end"
        aria-expanded={open}
        aria-controls={menuId}
        onClick={onToggle}
      />
      {badge !== null && (
        <span className="notification-badge" aria-hidden="true">
          {badge}
        </span>
      )}
      {open && (
        <div onClick={onMenuClick}>
          <Panel id={menuId} onClose={close} />
        </div>
      )}
    </div>
  );
}
