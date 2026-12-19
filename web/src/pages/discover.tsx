import { useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { animeKinds, discoverCategories, discoverLists, discoverSelection, type DiscoverSearch } from '../discover/discover';
import { DiscoverResults } from '../discover/DiscoverResults';
import { PageHeader } from '../ui/blocks';
import { keepScroll } from '../ui/scroll';

/** `/discover` (D127, „Stöbern“): aktuelle Filme, Serien und Anime von TMDB durchstöbern und ins Merkregal stellen. */
export function DiscoverPage({ search }: { readonly search: DiscoverSearch }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { category, list, kind } = discoverSelection(search);
  const go = (next: DiscoverSearch) => {
    void navigate({ to: '/discover', search: next, ...keepScroll });
  };
  return (
    <section className="discover-page" aria-labelledby="discover-title">
      <PageHeader id="discover-title" title={t('discover.title')} lead={t('discover.lead')} />
      <div className="discover-filters">
        <div className="segmented" role="group" aria-label={t('discover.category')}>
          {discoverCategories.map((c) => (
            <button key={c} type="button" aria-pressed={c === category} onClick={() => { go({ category: c, ...(search.list === undefined ? {} : { list: search.list }) }); }}>
              {t(`discover.categories.${c}`)}
            </button>
          ))}
        </div>
        <div className="segmented" role="group" aria-label={t('discover.list')}>
          {discoverLists.map((l) => (
            <button key={l} type="button" aria-pressed={l === list} onClick={() => { go({ ...search, list: l }); }}>
              {t(`discover.lists.${l}.${kind}`)}
            </button>
          ))}
        </div>
        {category === 'anime' && (
          <div className="segmented" role="group" aria-label={t('discover.kind')}>
            {animeKinds.map((k) => (
              <button key={k} type="button" aria-pressed={k === kind} onClick={() => { go({ ...search, kind: k }); }}>
                {t(`discover.kinds.${k}`)}
              </button>
            ))}
          </div>
        )}
      </div>
      <DiscoverResults category={category} list={list} kind={kind} />
    </section>
  );
}
