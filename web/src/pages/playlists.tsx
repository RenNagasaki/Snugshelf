import { Link, useNavigate } from '@tanstack/react-router';
import { useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { PlayButton } from '../player/PlayButton';
import { moveEntry, usePlaylist, usePlaylistActions, usePlaylists, type PlaylistView } from '../playlists/api';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { Image } from '../ui/Image';
import { cardSubtitle } from '../ui/PosterCard';
import '../playlists/playlists.css';
import { ListBones, Skeleton, TitleBones } from '../ui/Skeleton';

/** `/playlists` (D123): eigene Playlists, zuletzt geändert zuerst, und eine neue anlegen. */
export function PlaylistsPage() {
  const { t } = useTranslation();
  const playlists = usePlaylists();
  const actions = usePlaylistActions();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const create = (event: SyntheticEvent) => {
    event.preventDefault();
    const trimmed = name.trim();
    if (trimmed === '') return;
    actions.create.mutate(
      { name: trimmed, itemIds: [] },
      {
        onSuccess: (view) => {
          setName('');
          void navigate({ to: '/playlists/$id', params: { id: view.id } });
        },
      },
    );
  };
  return (
    <section className="playlists-page" aria-labelledby="playlists-title">
      <PageHeader id="playlists-title" title={t('playlists.title')} lead={t('playlists.lead')} />
      {playlists.isPending && (
        <Skeleton>
          <ListBones />
        </Skeleton>
      )}
      {playlists.isError && <ErrorText error={playlists.error} />}
      {playlists.data?.length === 0 && <p>{t('playlists.empty')}</p>}
      {playlists.data !== undefined && playlists.data.length > 0 && (
        <ul className="playlist-list">
          {playlists.data.map((p) => (
            <li key={p.id} className="card">
              <Link to="/playlists/$id" params={{ id: p.id }} className="playlist-name">
                {p.name}
              </Link>
              <span className="playlist-count">{t('playlists.count', { count: Number(p.entryCount) })}</span>
            </li>
          ))}
        </ul>
      )}
      <form onSubmit={create} className="playlist-new card">
        <label htmlFor="playlist-new-name">{t('playlists.newName')}</label>
        <input id="playlist-new-name" value={name} maxLength={100} onChange={(e) => { setName(e.target.value); }} />
        <button type="submit" disabled={actions.create.isPending || name.trim() === ''}>
          {t('playlists.create')}
        </button>
      </form>
      <ErrorText error={actions.create.error} />
    </section>
  );
}

function Rename({ playlist }: { readonly playlist: PlaylistView }) {
  const { t } = useTranslation();
  const actions = usePlaylistActions();
  const [name, setName] = useState(playlist.name);
  return (
    <form
      className="playlist-rename"
      onSubmit={(event) => {
        event.preventDefault();
        if (name.trim() !== '' && name.trim() !== playlist.name)
          actions.rename.mutate({ id: playlist.id, name: name.trim(), version: playlist.version });
      }}
    >
      <label htmlFor="playlist-rename">{t('playlists.rename')}</label>
      <input id="playlist-rename" value={name} maxLength={100} onChange={(e) => { setName(e.target.value); }} />
      <button type="submit" disabled={actions.rename.isPending}>
        {t('playlists.save')}
      </button>
      <ErrorText error={actions.rename.error} />
    </form>
  );
}

/**
 * `/playlists/$id` (D123): Einträge in Reihenfolge mit Hoch/Runter/Entfernen, „Alle abspielen“ startet den ersten mit
 * `?playlist=`, der Player springt am Ende zum nächsten. Löschen in zwei Schritten (keine `window.confirm`).
 */
export function PlaylistPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const playlist = usePlaylist(id);
  const actions = usePlaylistActions();
  const navigate = useNavigate();
  const [confirm, setConfirm] = useState(false);
  if (playlist.isPending)
    return (
      <Skeleton>
        <TitleBones />
        <ListBones />
      </Skeleton>
    );
  if (playlist.isError) return <ErrorText error={playlist.error} />;
  const view = playlist.data;
  const ids = view.entries.map((e) => e.entryId);
  const first = view.entries[0];
  const error = actions.reorder.error ?? actions.remove.error ?? actions.destroy.error;
  return (
    <section className="playlist-page" aria-labelledby="playlist-title">
      <Link to="/playlists" className="back-link">
        {t('playlists.back')}
      </Link>
      <PageHeader
        id="playlist-title"
        title={view.name}
        lead={t('playlists.count', { count: view.entries.length })}
      />
      <div className="actions">
        {first !== undefined && (
          <PlayButton id={first.item.id} kind={first.item.kind} className="button primary" playlist={view.id}>
            <span aria-hidden="true">▶ </span>
            {t('playlists.playAll')}
          </PlayButton>
        )}
        <button
          type="button"
          className="danger"
          onClick={() => {
            if (!confirm) {
              setConfirm(true);
              return;
            }
            actions.destroy.mutate(view.id, { onSuccess: () => void navigate({ to: '/playlists' }) });
          }}
        >
          {confirm ? t('playlists.deleteConfirm') : t('playlists.delete')}
        </button>
      </div>
      <Rename key={String(view.version)} playlist={view} />
      <ErrorText error={error} />
      {view.entries.length === 0 ? (
        <p>{t('playlists.noEntries')}</p>
      ) : (
        <ol className="playlist-entries" aria-label={t('playlists.entriesOf', { name: view.name })}>
          {view.entries.map((entry, i) => {
            const subtitle = cardSubtitle(entry.item);
            return (
              <li key={entry.entryId} className="playlist-entry">
                <span className="playlist-number" aria-hidden="true">
                  {i + 1}
                </span>
                <Image image={entry.item.poster} alt="" sizes="4rem" className="playlist-thumb" />
                <span className="playlist-entry-body">
                  <Link to="/item/$id" params={{ id: entry.item.id }}>
                    {entry.item.title}
                  </Link>
                  {subtitle !== null && <span className="playlist-entry-sub">{subtitle}</span>}
                </span>
                <span className="playlist-entry-actions">
                  <button
                    type="button"
                    disabled={i === 0 || actions.reorder.isPending}
                    aria-label={t('playlists.up', { title: entry.item.title })}
                    onClick={() => {
                      actions.reorder.mutate({ id: view.id, entryIds: moveEntry(ids, entry.entryId, -1) });
                    }}
                  >
                    <span aria-hidden="true">↑</span>
                  </button>
                  <button
                    type="button"
                    disabled={i === ids.length - 1 || actions.reorder.isPending}
                    aria-label={t('playlists.down', { title: entry.item.title })}
                    onClick={() => {
                      actions.reorder.mutate({ id: view.id, entryIds: moveEntry(ids, entry.entryId, 1) });
                    }}
                  >
                    <span aria-hidden="true">↓</span>
                  </button>
                  <button
                    type="button"
                    disabled={actions.remove.isPending}
                    aria-label={t('playlists.remove', { title: entry.item.title })}
                    onClick={() => {
                      actions.remove.mutate({ id: view.id, entryId: entry.entryId });
                    }}
                  >
                    {t('playlists.removeShort')}
                  </button>
                </span>
              </li>
            );
          })}
        </ol>
      )}
    </section>
  );
}
