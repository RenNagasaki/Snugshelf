import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useNavigate, useRouterState } from '@tanstack/react-router';
import { useEffect, useRef, useState, useSyncExternalStore, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { ApiError } from '../api/problem';
import { useAuth, useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { itemKeys } from '../ui/items';
import { PosterCard } from '../ui/PosterCard';
import './search.css';

/** Grenzen von `GET /search` (`ItemSearch` im Server): Begriff nach Trim 2 bis 100 Zeichen. */
export const minQueryLength = 2;
export const maxQueryLength = 100;

/** Pause nach dem letzten Tastendruck, bevor `GET /search` läuft (Plan `m2-search`, Rate-Limit `search`). */
export const searchDelayMs = 250;

/** ID des Suchfelds in der Kopfzeile: Ziel des Tastenkürzels `/` und von Pfeil hoch aus den Treffern. */
export const searchInputId = 'search-box-input';

/**
 * Suchbegriff, den Suchfeld (Slot `header`) und Suchseite teilen. Ein Speicher statt der URL: der Begriff in der URL
 * kommt verzögert zurück und würde schnelles Tippen überschreiben. Die Seite schreibt den verzögerten Begriff als `q`
 * in die URL (Neuladen, Teilen) und liest ihn beim ersten Aufruf.
 */
const termListeners = new Set<() => void>();
let currentTerm = '';

export function setSearchTerm(value: string): void {
  if (value === currentTerm) return;
  currentTerm = value;
  for (const listener of termListeners) listener();
}

function useSearchTerm(): string {
  return useSyncExternalStore(
    (listener) => {
      termListeners.add(listener);
      return () => termListeners.delete(listener);
    },
    () => currentTerm,
  );
}

/** `value`, sobald er sich `delay` ms nicht geändert hat. */
export function useDebounced<T>(value: T, delay: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => {
      setDebounced(value);
    }, delay);
    return () => {
      clearTimeout(timer);
    };
  }, [value, delay]);
  return debounced;
}

/** true, wenn der getrimmte Begriff die Grenzen des Servers einhält. */
export function isSearchable(term: string): boolean {
  return term.length >= minQueryLength && term.length <= maxQueryLength;
}

/**
 * Treffer für `term` (verzögert um {@link searchDelayMs}). Eine laufende Abfrage bricht React Query über ihr
 * `AbortSignal` ab, sobald sich der Begriff ändert (die alte Abfrage hat dann keinen Beobachter mehr). Kein Wiederholen:
 * der nächste Tastendruck fragt ohnehin neu, nach 429 erst recht nicht.
 */
export function useItemSearch(term: string) {
  const { api } = useServices();
  const debounced = useDebounced(term.trim(), searchDelayMs);
  const enabled = isSearchable(debounced);
  const query = useQuery({
    queryKey: itemKeys.search(debounced),
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/search', { params: { query: { q: debounced } }, signal })),
    enabled,
    retry: false,
    placeholderData: keepPreviousData,
  });
  return { debounced, enabled, query };
}

/** Links der Treffer in der Reihenfolge der Seite. */
function resultLinks(): HTMLAnchorElement[] {
  return [...document.querySelectorAll<HTMLAnchorElement>('.search-results .poster-link')];
}

/** Pfeiltasten in der Trefferliste: weiter und zurück, hoch vom ersten Treffer ins Suchfeld. Enter öffnet (Link). */
function moveFocus(event: KeyboardEvent<HTMLElement>): void {
  const forward = event.key === 'ArrowDown' || event.key === 'ArrowRight';
  const back = event.key === 'ArrowUp' || event.key === 'ArrowLeft';
  if (!forward && !back) return;
  const links = resultLinks();
  const index = links.findIndex((link) => link === document.activeElement);
  if (index < 0) return;
  event.preventDefault();
  if (back && index === 0) {
    document.getElementById(searchInputId)?.focus();
    return;
  }
  links[Math.min(Math.max(index + (forward ? 1 : -1), 0), links.length - 1)]?.focus();
}

/** Ziel ist ein Eingabefeld: dort tippt der User ein `/`, das Kürzel greift nicht. */
function isTyping(target: EventTarget | null): boolean {
  return target instanceof HTMLElement && (target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName));
}

/**
 * Suchfeld in der Kopfzeile (Slot `header`), nur für Angemeldete. Tippen führt zur Suchseite, `/` fokussiert das
 * Feld, Pfeil runter springt in die Treffer, Enter öffnet den ersten Treffer.
 */
export function SearchBox() {
  const { t } = useTranslation();
  const auth = useAuth();
  const navigate = useNavigate();
  const onSearchPage = useRouterState({ select: (state) => state.location.pathname === '/search' });
  const term = useSearchTerm();
  const input = useRef<HTMLInputElement>(null);

  useEffect(() => {
    const onKey = (event: globalThis.KeyboardEvent) => {
      if (event.key !== '/' || event.ctrlKey || event.metaKey || event.altKey || isTyping(event.target)) return;
      event.preventDefault();
      input.current?.focus();
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
    };
  }, []);

  if (auth.status !== 'signedIn') return null;

  const change = (value: string) => {
    setSearchTerm(value);
    if (!onSearchPage) void navigate({ to: '/search' });
  };
  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === 'ArrowDown') {
      const first = resultLinks()[0];
      if (first !== undefined) {
        event.preventDefault();
        first.focus();
      }
    }
  };
  return (
    <form
      role="search"
      className="search-box"
      onSubmit={(event) => {
        event.preventDefault();
        const first = resultLinks()[0];
        if (first !== undefined) first.click();
        else if (!onSearchPage) void navigate({ to: '/search' });
      }}
    >
      <input
        ref={input}
        id={searchInputId}
        type="search"
        aria-label={t('search.label')}
        aria-keyshortcuts="/"
        placeholder={t('search.placeholder')}
        autoComplete="off"
        maxLength={maxQueryLength}
        value={term}
        onChange={(event) => {
          change(event.target.value);
        }}
        onKeyDown={onKeyDown}
      />
    </form>
  );
}

/** Suchseite (`/search?q=`): Treffer als `PosterCard`-Liste, Hinweise für leeren Begriff, keine Treffer und 429. */
export function SearchPage({ q }: { readonly q?: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const term = useSearchTerm();
  const { debounced, enabled, query } = useItemSearch(term);

  // Beim ersten Aufruf mit ?q= (Neuladen, geteilter Link) den Begriff übernehmen.
  const initial = useRef(q);
  useEffect(() => {
    if (initial.current !== undefined && currentTerm === '') setSearchTerm(initial.current);
    else initial.current = undefined;
  }, []);
  // Den verzögerten Begriff in die URL, ohne neuen Verlaufseintrag (erst, wenn der Begriff aus ?q= angekommen ist).
  useEffect(() => {
    if (initial.current !== undefined) {
      if (debounced === initial.current) initial.current = undefined;
      return;
    }
    void navigate({ to: '/search', search: debounced === '' ? {} : { q: debounced }, replace: true });
  }, [debounced, navigate]);

  const rateLimited = query.error instanceof ApiError && query.error.problem.status === 429;
  let body;
  if (!enabled) body = <p>{t('search.hint', { count: minQueryLength })}</p>;
  else if (rateLimited)
    body = (
      <p className="notice" role="status">
        {t('search.rateLimited')}
      </p>
    );
  else if (query.isError) body = <ErrorText error={query.error} />;
  else if (query.data === undefined) body = <p>{t('app.loading')}</p>;
  else if (query.data.items.length === 0)
    body = (
      <p role="status">
        {t('search.noResults', { query: debounced })}
      </p>
    );
  else
    body = (
      <>
        <p className="sr-only" role="status">
          {t('search.count', { count: query.data.items.length })}
        </p>
        <ul className="search-results" aria-label={t('search.results')} onKeyDown={moveFocus}>
          {query.data.items.map((card) => (
            <li key={card.id}>
              <PosterCard card={card} />
            </li>
          ))}
        </ul>
      </>
    );
  return (
    <section className="search-page" aria-busy={query.isFetching}>
      <h2>{t('search.title')}</h2>
      {body}
    </section>
  );
}
