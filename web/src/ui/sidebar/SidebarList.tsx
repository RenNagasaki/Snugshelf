import { Fragment, useEffect, useId, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { IconButton } from '../IconButton';
import { Icon, iconPaths } from '../icons';
import { useSidebarOrder } from './api';
import { applyOrder, mergeForSave, moveBy, moveIndex, moveTo, resetOrder, targetIndex, type SidebarLink } from './order';
import './sidebar.css';

/** Source of sidebar links: an area's `nav` entry of group `main` (`routes/root.tsx`). */
export interface SidebarSource {
  readonly useLinks: () => readonly SidebarLink[];
}

/**
 * Links of every source. `sources` is the static `nav` array of the router context, built once at start, so the
 * number and order of these hook calls never change; visibility is filtered by the caller afterwards.
 */
export function useSidebarLinks(sources: readonly SidebarSource[]): (readonly SidebarLink[])[] {
  return sources.map((source) => source.useLinks());
}

type Focus = { readonly key: string; readonly control: 'handle' | 'up' | 'down' } | null;

interface Drag {
  readonly key: string;
  readonly from: number;
  readonly startY: number;
  readonly rows: readonly { readonly top: number; readonly height: number }[];
  offset: number;
}

/**
 * The flat sidebar list of the signed-in user (D150) under the heading "Shelves": links in the saved order, the pencil
 * at the end of the heading row switches to the reorder mode (reset and done take its place; drag on the handle,
 * arrow keys, Home/End, move buttons as the single-pointer alternative).
 */
export function SidebarList({ links, userId, label }: { readonly links: readonly SidebarLink[]; readonly userId: string; readonly label: string }) {
  const { t } = useTranslation();
  const { order, save, flush, error } = useSidebarOrder(userId);
  const [editing, setEditing] = useState(false);
  const [announcement, setAnnouncement] = useState('');
  const [focus, setFocus] = useState<Focus>(null);
  const editRef = useRef<HTMLButtonElement>(null);
  const listRef = useRef<HTMLOListElement>(null);
  const drag = useRef<Drag | null>(null);
  const hintId = useId();
  const ordered = applyOrder(links, order);
  const rows = ordered.filter((link) => link.placeholder !== true);
  const keys = rows.map((link) => link.key);

  useEffect(() => {
    if (focus === null) return;
    const selector = `[data-key="${CSS.escape(focus.key)}"] [data-control="${focus.control}"]`;
    listRef.current?.querySelector<HTMLButtonElement>(selector)?.focus();
  }, [focus, order]);

  useEffect(
    () => () => {
      flush();
    },
    [flush],
  );

  const apply = (next: readonly string[], key: string, control: 'handle' | 'up' | 'down') => {
    save(mergeForSave(next, order));
    const position = next.indexOf(key);
    const row = rows.find((r) => r.key === key);
    setAnnouncement(t('nav.sidebar.position', { label: row?.label ?? '', position: position + 1, count: next.length }));
    const atEdge = (control === 'up' && position === 0) || (control === 'down' && position === next.length - 1);
    setFocus({ key, control: atEdge ? (control === 'up' ? 'down' : 'up') : control });
  };

  const leave = () => {
    flush();
    setEditing(false);
    setAnnouncement('');
    setFocus(null);
    requestAnimationFrame(() => editRef.current?.focus());
  };

  const enter = () => {
    setEditing(true);
    const first = rows[0];
    if (first !== undefined) setFocus({ key: first.key, control: 'handle' });
  };

  const onHandleKey = (event: KeyboardEvent<HTMLButtonElement>, key: string) => {
    const next =
      event.key === 'ArrowUp' ? moveBy(keys, key, -1)
      : event.key === 'ArrowDown' ? moveBy(keys, key, 1)
      : event.key === 'Home' ? moveTo(keys, key, 'first')
      : event.key === 'End' ? moveTo(keys, key, 'last')
      : null;
    if (next === null) return;
    event.preventDefault();
    apply(next, key, 'handle');
  };

  const onListKey = (event: KeyboardEvent) => {
    // The narrow panel closes on Escape too: the first Escape only leaves the reorder mode.
    if (event.key !== 'Escape') return;
    event.stopPropagation();
    leave();
  };

  const onPointerDown = (event: PointerEvent<HTMLButtonElement>, key: string) => {
    if (event.button !== 0) return;
    const items = [...(listRef.current?.querySelectorAll<HTMLElement>('li[data-key]') ?? [])];
    const from = items.findIndex((li) => li.dataset.key === key);
    if (from < 0) return;
    event.currentTarget.setPointerCapture(event.pointerId);
    drag.current = { key, from, startY: event.clientY, offset: 0, rows: items.map((li) => li.getBoundingClientRect()) };
  };

  const onPointerMove = (event: PointerEvent<HTMLButtonElement>) => {
    const current = drag.current;
    if (current === null) return;
    current.offset = event.clientY - current.startY;
    const li = event.currentTarget.closest('li');
    li?.classList.add('dragging');
    li?.style.setProperty('--drag-offset', `${String(current.offset)}px`);
  };

  const onPointerUp = (event: PointerEvent<HTMLButtonElement>) => {
    const current = drag.current;
    drag.current = null;
    const li = event.currentTarget.closest('li');
    li?.classList.remove('dragging');
    li?.style.removeProperty('--drag-offset');
    if (current === null || current.offset === 0) return;
    const row = current.rows[current.from];
    if (row === undefined) return;
    const to = targetIndex(current.rows, current.from, row.top + row.height / 2 + current.offset);
    if (to !== current.from) apply(moveIndex(keys, current.from, to), current.key, 'handle');
  };

  return (
    <nav aria-label={label} className="sidebar-nav">
      <div className="sidebar-group">
        <div className="sidebar-heading">
          <p className="eyebrow sidebar-label">{t('nav.sidebar.heading')}</p>
          {editing ? (
            <div className="sidebar-heading-actions">
              <IconButton
                icon="restore"
                className="sidebar-edit"
                size={18}
                label={t('nav.sidebar.reset')}
                tip="below"
                tipAlign="end"
                onClick={() => {
                  save(resetOrder(keys, order));
                  setAnnouncement(t('nav.sidebar.resetDone'));
                }}
              />
              <IconButton icon="check" className="sidebar-edit" size={18} label={t('nav.sidebar.done')} tip="below" tipAlign="end" onClick={leave} />
            </div>
          ) : (
            <IconButton ref={editRef} icon="edit" className="sidebar-edit" size={18} label={t('nav.sidebar.customize')} tip="below" tipAlign="end" onClick={enter} />
          )}
        </div>
        {error !== null && (
          <p className="sidebar-error" role="alert">
            {t('nav.sidebar.saveError')}
          </p>
        )}
        {editing ? (
          <div className="sidebar-reorder" onKeyDown={onListKey}>
            <p id={hintId} className="sr-only">
              {t('nav.sidebar.hint')}
            </p>
            <ol ref={listRef} aria-label={t('nav.sidebar.listLabel')}>
              {rows.map((row, index) => (
                <li key={row.key} data-key={row.key}>
                  <button
                    type="button"
                    className="sidebar-handle"
                    data-control="handle"
                    aria-label={t('nav.sidebar.move', { label: row.label })}
                    aria-describedby={hintId}
                    onKeyDown={(event) => {
                      onHandleKey(event, row.key);
                    }}
                    onPointerDown={(event) => {
                      onPointerDown(event, row.key);
                    }}
                    onPointerMove={onPointerMove}
                    onPointerUp={onPointerUp}
                    onPointerCancel={onPointerUp}
                  >
                    <Icon d={iconPaths.grip} size={18} />
                  </button>
                  <span className="sidebar-row-label">{row.label}</span>
                  <IconButton
                    icon="up"
                    className="sidebar-step"
                    size={16}
                    data-control="up"
                    label={t('nav.sidebar.moveUp', { label: row.label })}
                    tip="below"
                    tipAlign="end"
                    disabled={index === 0}
                    onClick={() => {
                      apply(moveBy(keys, row.key, -1), row.key, 'up');
                    }}
                  />
                  <IconButton
                    icon="down"
                    className="sidebar-step"
                    size={16}
                    data-control="down"
                    label={t('nav.sidebar.moveDown', { label: row.label })}
                    tip="below"
                    tipAlign="end"
                    disabled={index === rows.length - 1}
                    onClick={() => {
                      apply(moveBy(keys, row.key, 1), row.key, 'down');
                    }}
                  />
                </li>
              ))}
            </ol>
            <p className="sr-only" role="status">
              {announcement}
            </p>
          </div>
        ) : (
          ordered.map((link) => <Fragment key={link.key}>{link.link}</Fragment>)
        )}
      </div>
    </nav>
  );
}
