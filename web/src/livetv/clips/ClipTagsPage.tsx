import { useNavigate, useSearch } from '@tanstack/react-router';
import { useCallback, useEffect, useId, useRef, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/problem';
import { PageHeader } from '../../ui/blocks';
import { useDebounced } from '../../ui/debounce';
import { ErrorText } from '../../ui/forms';
import { useLibraries } from '../../ui/libraries';
import { keepScroll } from '../../ui/scroll';
import { ListBones, Skeleton } from '../../ui/Skeleton';
import { useClips, useClipTags, usePutClipTags, type ClipFilter } from '../api';
import { useChannelEvents } from '../events';
import '../livetv.css';
import { toInt, type ClipTagsSearch, type ClipView } from '../model';
import { formatClipRuntime, maxQueryLength, titleFilterDelayMs, withoutTag, withTag } from './clipTags';
import './clips.css';

const createForbidden = 'channel.create_forbidden';

/** Filters for `GET /clips`: only the set ones (empty = absent), the title capped like the server. */
function clipFilter(search: ClipTagsSearch): ClipFilter {
  const { libraryId, tag } = search;
  const q = search.q?.slice(0, maxQueryLength);
  return {
    ...(libraryId === undefined || libraryId === '' ? {} : { libraryId }),
    ...(tag === undefined || tag === '' ? {} : { tag }),
    ...(q === undefined || q === '' ? {} : { q }),
  };
}

/**
 * Clip tags `/livetv/clips`: clips filtered by library, tag and title (search params), each with its tags; folder
 * tags are read only, manual tags are added and removed through `PUT /clips/{itemId}/tags`.
 */
export function ClipTagsPage() {
  const { t } = useTranslation();
  const id = useId();
  useChannelEvents();
  const search = useSearch({ from: '/livetv/clips' });
  const navigate = useNavigate();
  const filter = clipFilter(search);
  const clips = useClips(filter);
  const counts = useClipTags(search.libraryId);
  const libraries = useLibraries();
  const clipLibraries = (libraries.data ?? []).filter((l) => l.type === 'clips' && l.deletingAt === null);
  const [title, setTitle] = useState(filter.q ?? '');
  const debounced = useDebounced(title.trim(), titleFilterDelayMs);
  const sent = useRef(debounced);

  const setFilter = useCallback(
    (patch: Partial<Record<keyof ClipTagsSearch, string>>) => {
      void navigate({
        to: '/livetv/clips',
        search: (previous) => clipFilter({ ...previous, ...patch }),
        replace: true,
        ...keepScroll,
      });
    },
    [navigate],
  );

  useEffect(() => {
    if (debounced === sent.current) return;
    sent.current = debounced;
    setFilter({ q: debounced });
  }, [debounced, setFilter]);

  const forbidden = clips.error instanceof ApiError && clips.error.problem.code === createForbidden;
  const items = clips.data?.pages.flatMap((page) => page.items) ?? [];
  const tagChoices = (counts.data ?? []).map((c) => ({ tag: c.tag, label: t('livetvFiller.clips.tagCount', { tag: c.tag, clips: toInt(c.count) }) }));
  if (search.tag !== undefined && !tagChoices.some((c) => c.tag === search.tag)) tagChoices.unshift({ tag: search.tag, label: search.tag });

  return (
    <section className="livetv" data-page="livetv-clips">
      <PageHeader title={t('livetv.pages.clips')} lead={t('livetvFiller.clips.lead')} />
      {forbidden ? (
        <ErrorText error={clips.error} />
      ) : (
        <>
          <div className="livetv-clip-filters" role="search" aria-label={t('livetvFiller.clips.filters')}>
            <div className="field">
              <label htmlFor={`${id}-library`}>{t('livetvFiller.clips.library')}</label>
              <select id={`${id}-library`} value={search.libraryId ?? ''} onChange={(e) => { setFilter({ libraryId: e.target.value }); }}>
                <option value="">{t('livetvFiller.clips.allLibraries')}</option>
                {clipLibraries.map((library) => (
                  <option key={library.id} value={library.id}>
                    {library.name}
                  </option>
                ))}
              </select>
            </div>
            <div className="field">
              <label htmlFor={`${id}-tag`}>{t('livetvFiller.clips.tag')}</label>
              <select id={`${id}-tag`} value={search.tag ?? ''} onChange={(e) => { setFilter({ tag: e.target.value }); }}>
                <option value="">{t('livetvFiller.clips.allTags')}</option>
                {tagChoices.map((choice) => (
                  <option key={choice.tag} value={choice.tag}>
                    {choice.label}
                  </option>
                ))}
              </select>
            </div>
            <div className="field">
              <label htmlFor={`${id}-title`}>{t('livetvFiller.clips.title')}</label>
              <input
                id={`${id}-title`}
                type="search"
                maxLength={maxQueryLength}
                value={title}
                onChange={(e) => { setTitle(e.target.value.slice(0, maxQueryLength)); }}
              />
            </div>
          </div>
          {clips.isPending ? (
            <Skeleton>
              <ListBones />
            </Skeleton>
          ) : clips.isError ? (
            <ErrorText error={clips.error} />
          ) : items.length === 0 ? (
            <p className="livetv-empty">{t('livetvFiller.clips.empty')}</p>
          ) : (
            <>
              <ul className="livetv-list" aria-label={t('livetvFiller.clips.list')}>
                {items.map((clip) => (
                  <ClipRow key={clip.id} clip={clip} />
                ))}
              </ul>
              {clips.hasNextPage && (
                <div className="actions">
                  <button type="button" disabled={clips.isFetchingNextPage} onClick={() => void clips.fetchNextPage()}>
                    {t('livetvFiller.clips.loadMore')}
                  </button>
                </div>
              )}
            </>
          )}
        </>
      )}
    </section>
  );
}

/** One clip: its tags as shown by `GET /clips` (never the PUT response) and the input for a new manual tag. */
function ClipRow({ clip }: { readonly clip: ClipView }) {
  const { t } = useTranslation();
  const id = useId();
  const put = usePutClipTags();
  const [draft, setDraft] = useState('');
  const [hint, setHint] = useState<{ readonly text: string; readonly error: boolean } | null>(null);
  const runtime = formatClipRuntime(clip.runtimeMs);
  const age = toInt(clip.effectiveAgeRating);
  const meta = [runtime, age === null ? t('livetvFiller.clips.unrated') : t('livetv.age', { age })].filter((part) => part !== null);

  const add = (event: SyntheticEvent) => {
    event.preventDefault();
    const result = withTag(clip.tags, draft);
    if (result.kind === 'refused') {
      setHint({ text: t(`livetvFiller.clips.refused.${result.reason}`), error: true });
      return;
    }
    if (result.kind === 'present') {
      setHint({ text: t('livetvFiller.clips.present', { tag: result.tag }), error: false });
      setDraft('');
      return;
    }
    setHint(null);
    put.mutate({ itemId: clip.id, tags: result.manual }, { onSuccess: () => { setDraft(''); } });
  };

  const remove = (tag: string) => {
    setHint(null);
    put.mutate({ itemId: clip.id, tags: withoutTag(clip.tags, tag) });
  };

  return (
    <li className="livetv-row livetv-clip">
      <div className="livetv-row-main">
        <h3 className="livetv-row-name">{clip.title}</h3>
        <p className="livetv-clip-meta">{meta.join(' \u00b7 ')}</p>
        {clip.tags.length === 0 ? (
          <p className="livetv-empty">{t('livetvFiller.clips.noTags')}</p>
        ) : (
          <ul className="livetv-clip-tags" aria-label={t('livetvFiller.clips.tagsOf', { title: clip.title })}>
            {clip.tags.map((tag) => (
              <li key={tag.tag} className="tag">
                {tag.tag}
                {tag.source === 'folder' ? (
                  <>
                    {' '}
                    <span className="livetv-clip-folder">{t('livetvFiller.clips.folder')}</span>
                  </>
                ) : (
                  <button type="button" className="livetv-clip-remove" disabled={put.isPending} onClick={() => { remove(tag.tag); }}>
                    <span aria-hidden="true">{'\u00d7'}</span>
                    <span className="sr-only">{t('livetvFiller.clips.remove', { tag: tag.tag, title: clip.title })}</span>
                  </button>
                )}
              </li>
            ))}
          </ul>
        )}
        <form className="livetv-clip-add" noValidate onSubmit={add}>
          <label htmlFor={`${id}-tag`}>
            {t('livetvFiller.clips.newTag')} <span className="sr-only">{t('livetvFiller.clips.forTitle', { title: clip.title })}</span>
          </label>
          <input
            id={`${id}-tag`}
            value={draft}
            aria-invalid={hint?.error === true ? true : undefined}
            aria-describedby={hint === null ? undefined : `${id}-hint`}
            onChange={(e) => {
              setDraft(e.target.value);
              setHint(null);
            }}
          />
          <button type="submit" disabled={put.isPending}>
            {t('livetvFiller.clips.add')} <span className="sr-only">{t('livetvFiller.clips.toTitle', { title: clip.title })}</span>
          </button>
        </form>
        {hint !== null && (
          <p id={`${id}-hint`} className={hint.error ? 'error' : 'hint'}>
            {hint.text}
          </p>
        )}
        <ErrorText error={put.error} />
      </div>
    </li>
  );
}
