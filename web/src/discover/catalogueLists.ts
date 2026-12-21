import { queryOptions, useQuery } from '@tanstack/react-query';
import { ApiError } from '../api/problem';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { libraryProviders, type MetadataProviderView } from '../metadata/providers';
import type { LibraryTypeView, LibraryView } from '../ui/libraries';

export type DiscoverListsView = components['schemas']['DiscoverListsView'];
export type CatalogueProvider = components['schemas']['DiscoverProviderView'];
export type CatalogueList = components['schemas']['DiscoverListInfo'];
export type LibraryCondition = components['schemas']['DiscoverLibraryCondition'];

/** One catalogue list with the provider that serves it. */
export interface ListRef {
  readonly provider: CatalogueProvider;
  readonly list: CatalogueList;
}

/** A chosen list in the URL: provider id and list key (`GET /discover?provider=&list=`). */
export interface ListChoice {
  readonly provider: string;
  readonly list: string;
}

/** Answer of a page that has to fix its URL: the search to replace it with (`{}` = the default list). */
export interface Selection {
  readonly selected: ListRef;
  readonly replaceWith: ListChoice | Record<string, never> | null;
}

const providerPattern = /^[a-z0-9][a-z0-9.-]{0,31}$/;
const listPattern = /^[A-Za-z0-9][A-Za-z0-9.-]{0,63}$/;

/** `GET /discover/lists` (D169 (6)): the lists of every active catalogue provider; empty providers = no Discover. */
export function discoverListsQuery(api: ApiClient) {
  return queryOptions({
    queryKey: ['catalogue-lists'] as const,
    queryFn: async () => unwrap(await api.GET('/api/v1/discover/lists')),
  });
}

export function useDiscoverLists() {
  const { api } = useServices();
  return useQuery(discoverListsQuery(api));
}

/** 409 `feature.unavailable` (ADDONS.md 9.2): no active catalogue provider, so the page is drawn as without Discover. */
export function isFeatureUnavailable(error: unknown): boolean {
  return error instanceof ApiError && error.problem.status === 409 && error.problem.code === 'feature.unavailable';
}

/** Library setting `key` is on: only JSON `true` counts, an absent key is off. */
export function librarySettingOn(settings: unknown, key: string): boolean {
  return typeof settings === 'object' && settings !== null && (settings as Record<string, unknown>)[key] === true;
}

export function passesCondition(condition: LibraryCondition | null, settings: unknown): boolean {
  return condition === null || librarySettingOn(settings, condition.settingKey) === condition.value;
}

function select(view: DiscoverListsView | undefined, keep: (list: CatalogueList) => boolean): CatalogueProvider[] {
  return (view?.providers ?? []).map((p) => ({ ...p, lists: p.lists.filter(keep) })).filter((p) => p.lists.length > 0);
}

/**
 * Lists of `/discover`: every list with the place `discover`. The library condition is a condition of a library, so it
 * does not filter here (the anime lists stay on `/discover` as before D169).
 */
export function discoverPlaceLists(view: DiscoverListsView | undefined): CatalogueProvider[] {
  return select(view, (l) => l.places.includes('discover'));
}

/** `/discover` exists while a catalogue provider has a `discover` list; `false` also while the lists load or failed. */
export function hasDiscover(view: DiscoverListsView | undefined): boolean {
  return discoverPlaceLists(view).length > 0;
}

/**
 * Lists of a library's Stoebern tab (D169 (6), developer decision 2026-12-21): place `library`, of the catalogue providers
 * in the library's effective metadata provider list (`effectiveProviders`), library condition met; the content kind
 * filters only when the library type has one.
 */
export function libraryPlaceLists(
  view: DiscoverListsView | undefined,
  library: Pick<LibraryView, 'type' | 'settings'>,
  type: LibraryTypeView | undefined,
  providers: readonly MetadataProviderView[] | undefined,
): CatalogueProvider[] {
  const listed = new Set(libraryProviders(library, type, providers).map((p) => p.id));
  const contentKind = type?.contentKind ?? null;
  return select(
    { providers: (view?.providers ?? []).filter((p) => listed.has(p.id)) },
    (l) => l.places.includes('library') && (contentKind === null || l.contentKind === contentKind) && passesCondition(l.libraryCondition, library.settings),
  );
}

export function allLists(providers: readonly CatalogueProvider[]): ListRef[] {
  return providers.flatMap((provider) => provider.lists.map((list) => ({ provider, list })));
}

function pick(value: unknown, pattern: RegExp): string | undefined {
  return typeof value === 'string' && pattern.test(value) ? value : undefined;
}

export type ListSearch = { provider?: string; list?: string };

/** `validateSearch` of a page with a list choice: a provider id and a list key of the right form, nothing else. */
export function parseListSearch(search: Record<string, unknown>): ListSearch {
  const provider = pick(search.provider, providerPattern);
  const list = pick(search.list, listPattern);
  return { ...(provider === undefined ? {} : { provider }), ...(list === undefined ? {} : { list }) };
}

export type DiscoverSearch = ListSearch & { category?: string; kind?: string };

/** `validateSearch` of `/discover`: provider and list key, or the legacy `category`/`list`/`kind` of old links. */
export function parseDiscoverSearch(search: Record<string, unknown>): DiscoverSearch {
  const base = parseListSearch(search);
  if (base.provider !== undefined) return base;
  const category = pick(search.category, listPattern);
  const kind = pick(search.kind, listPattern);
  return { ...base, ...(category === undefined ? {} : { category }), ...(kind === undefined ? {} : { kind }) };
}

/**
 * The list an old link (`category`, `list`, `kind` before D169) means, through the legacy triples the server returns:
 * the first list matching every given value; a kind the category does not have is ignored, as the server did.
 */
export function legacyList(lists: readonly ListRef[], search: { readonly category?: string | undefined; readonly list?: string | undefined; readonly kind?: string | undefined }): ListRef | undefined {
  const match = (withKind: boolean) =>
    lists.find(({ list: { legacy } }) =>
      legacy !== null
      && (search.category === undefined || legacy.category === search.category)
      && (search.list === undefined || legacy.list === search.list)
      && (!withKind || search.kind === undefined || legacy.kind === search.kind));
  return match(true) ?? match(false);
}

export function sameList(a: ListRef, b: ListRef): boolean {
  return a.provider.id === b.provider.id && a.list.key === b.list.key;
}

function choiceOf(ref: ListRef, first: ListRef): ListChoice | Record<string, never> {
  return sameList(ref, first) ? {} : { provider: ref.provider.id, list: ref.list.key };
}

/**
 * The list a page shows for its search: the named provider and key; else an old link mapped through the legacy triples;
 * else the first list. `replaceWith` is set when the URL names something else than what is shown (old link, unknown
 * key, or the default written out), `null` while it already fits. `null` overall without any list.
 */
export function selectList(providers: readonly CatalogueProvider[], search: DiscoverSearch): Selection | null {
  const lists = allLists(providers);
  const first = lists[0];
  if (first === undefined) return null;
  if (search.provider !== undefined) {
    const named = lists.find((r) => r.provider.id === search.provider && r.list.key === search.list);
    if (named === undefined) return { selected: first, replaceWith: {} };
    return { selected: named, replaceWith: sameList(named, first) ? {} : null };
  }
  if (search.list === undefined && search.category === undefined && search.kind === undefined) return { selected: first, replaceWith: null };
  const legacy = legacyList(lists, search);
  return legacy === undefined ? { selected: first, replaceWith: {} } : { selected: legacy, replaceWith: choiceOf(legacy, first) };
}

/** Search of a chosen list: the first list of the page drops out (default). */
export function searchOf(providers: readonly CatalogueProvider[], ref: ListRef): ListChoice | Record<string, never> {
  const first = allLists(providers)[0];
  return first === undefined ? {} : choiceOf(ref, first);
}

/** Group key of a list; lists without a group form one group named after their provider. */
export function groupOf(list: CatalogueList): string {
  return list.group ?? '';
}

export function groupLabel(ref: ListRef): string {
  return ref.list.groupLabel ?? ref.provider.label;
}

function unique<T>(values: readonly T[]): T[] {
  return values.filter((v, i) => values.indexOf(v) === i);
}

/** The controls of `/discover` for the shown list: providers, groups of its provider, kinds of its group, its lists. */
export function discoverControls(providers: readonly CatalogueProvider[], selected: ListRef) {
  const provider = providers.find((p) => p.id === selected.provider.id) ?? selected.provider;
  const refs = provider.lists.map((list) => ({ provider, list }));
  const group = groupOf(selected.list);
  const inGroup = refs.filter((r) => groupOf(r.list) === group);
  const groups = refs.filter((r, i) => refs.findIndex((x) => groupOf(x.list) === groupOf(r.list)) === i);
  const kinds = unique(inGroup.map((r) => r.list.contentKind));
  const lists = inGroup.filter((r) => r.list.contentKind === selected.list.contentKind);
  return { refs, groups, kinds, lists, inGroup };
}

/** The list with the same label among `candidates`, else the first: switching group or kind keeps "Popular" popular. */
export function sameOrFirst(candidates: readonly ListRef[], label: string): ListRef | undefined {
  return candidates.find((r) => r.list.label === label) ?? candidates[0];
}

/** Label of the catalogue provider of `catalogueId` (`<provider>:<key>`); `undefined` for a provider not listed (or loading). */
export function catalogueProviderLabel(view: DiscoverListsView | undefined, catalogueId: string): string | undefined {
  const colon = catalogueId.indexOf(':');
  if (colon <= 0) return undefined;
  const id = catalogueId.slice(0, colon);
  return view?.providers.find((p) => p.id === id)?.label;
}
