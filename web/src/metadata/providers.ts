import { queryOptions, useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import type { LibraryTypeView, LibraryView } from '../ui/libraries';

export type MetadataProviderView = components['schemas']['MetadataProviderView'];

/** Setting keys of the core (`CoreLibrarySettings`, D169 (4)). */
export const providersKey = 'MetadataProviders';
export const fileOrdering = 'file';

/** `GET /metadata-providers`: registered at this start; `active` follows the addon state, so it is not kept forever. */
export function metadataProvidersQuery(api: ApiClient, language: string) {
  return queryOptions({
    queryKey: ['metadata-providers', language],
    queryFn: async () => unwrap(await api.GET('/api/v1/metadata-providers')).providers,
  });
}

/** Every registered metadata provider in registry order; `data` is `undefined` while loading or after an error. */
export function useMetadataProviders() {
  const { api } = useServices();
  const { i18n } = useTranslation();
  return useQuery(metadataProvidersQuery(api, i18n.language));
}

/** The stored provider list of a library; `null` when absent or not a list of ids (the type's default applies). */
export function storedProviders(settings: LibraryView['settings'] | undefined): string[] | null {
  const value = (settings as Record<string, unknown> | undefined)?.[providersKey];
  return Array.isArray(value) && value.every((id) => typeof id === 'string') ? value : null;
}

/** Providers that serve a kind of the type, in registry order: the ones a library of the type may list. */
export function servingProviders(providers: readonly MetadataProviderView[], type: LibraryTypeView | undefined): MetadataProviderView[] {
  const kinds = new Set(type?.kinds.map((k) => k.name) ?? []);
  return providers.filter((p) => p.kinds.some((kind) => kinds.has(kind)));
}

/** The ids the library asks for: the stored list or the type's default, without duplicates. */
export function listedProviderIds(stored: readonly string[] | null, type: LibraryTypeView | undefined): string[] {
  return [...new Set(stored ?? type?.defaultMetadataProviders ?? [])];
}

/**
 * The effective list (decision 4, `MetadataProviderRegistry.EffectiveList`): the listed ids that are registered and serve
 * a kind of the type, in list order. Activity does not count here.
 */
export function effectiveProviders(
  stored: readonly string[] | null,
  type: LibraryTypeView | undefined,
  providers: readonly MetadataProviderView[],
): MetadataProviderView[] {
  const serving = new Map(servingProviders(providers, type).map((p) => [p.id, p]));
  return listedProviderIds(stored, type).flatMap((id) => serving.get(id) ?? []);
}

/** The effective providers of a library (`[]` while providers or types load). */
export function libraryProviders(
  library: Pick<LibraryView, 'type' | 'settings'> | undefined,
  type: LibraryTypeView | undefined,
  providers: readonly MetadataProviderView[] | undefined,
): MetadataProviderView[] {
  return library === undefined || providers === undefined ? [] : effectiveProviders(storedProviders(library.settings), type, providers);
}

/** The ordering without a stored value (decision 8): the first ordering of the first provider that reports one, else `file`. */
export function defaultOrdering(effective: readonly MetadataProviderView[]): { readonly value: string; readonly label: string | null } {
  const ordering = effective.find((p) => p.orderings.length > 0)?.orderings[0];
  return ordering === undefined ? { value: fileOrdering, label: null } : ordering;
}

export interface OrderingOption {
  readonly value: string;
  /** `null` for `file` and for a stored value no provider of the list reports: the caller names them. */
  readonly label: string | null;
  /** The provider is not active: the API refuses choosing it, a stored value stays. */
  readonly inactive: boolean;
  /** A stored value no provider of the list reports any more. */
  readonly unavailable: boolean;
}

/** `file`, then the orderings of the effective providers in list order; a `current` value outside them stays, marked. */
export function orderingOptions(effective: readonly MetadataProviderView[], current: string): OrderingOption[] {
  const options: OrderingOption[] = [
    { value: fileOrdering, label: null, inactive: false, unavailable: false },
    ...effective.flatMap((p) => p.orderings.map((o) => ({ value: o.value, label: o.label, inactive: !p.active, unavailable: false }))),
  ];
  if (current !== '' && !options.some((o) => o.value === current)) options.push({ value: current, label: null, inactive: false, unavailable: true });
  return options;
}

/** Providers of the effective list that serve `kind` (the fix-match target, `ItemService.MatchTargetAsync`). */
export function providersForKind(effective: readonly MetadataProviderView[], kind: string): MetadataProviderView[] {
  return effective.filter((p) => p.kinds.includes(kind));
}

/** The search choice of fix-match (decision 7): searching providers; the first active one is preselected like the API's default. */
export function searchChoice(serving: readonly MetadataProviderView[]): { readonly providers: MetadataProviderView[]; readonly preselected: string | null } {
  const providers = serving.filter((p) => p.search);
  return { providers, preselected: (providers.find((p) => p.active) ?? providers[0])?.id ?? null };
}

/** Keys a manual match offers: the identity keys of the serving providers, in list order. */
export function manualMatchKeys(serving: readonly MetadataProviderView[]): string[] {
  return [...new Set(serving.flatMap((p) => p.identityKeys))];
}
