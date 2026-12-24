import type { components } from '../../api/schema.gen';

export type AddonInspection = components['schemas']['AddonInspection'];
export type AddonCommitted = components['schemas']['AddonCommitted'];
export type AddonRepositoryEntryView = components['schemas']['AddonRepositoryEntryView'];

/** Where the package of `POST /addons/install/inspect` comes from. */
export type InspectSource =
  { readonly url: string; readonly sha256: string } | { readonly repositoryId: string; readonly addonId: string; readonly version: string };

/** The trust line of an inspection: a trusted key (by name, else fingerprint), an unknown key, or no signature. */
export type InspectionTrust =
  { readonly kind: 'signedBy'; readonly key: string } | { readonly kind: 'unknownKey'; readonly fingerprint: string } | { readonly kind: 'unsigned' };

export function inspectionTrust(inspection: Pick<AddonInspection, 'trust' | 'keyFingerprint' | 'keyName'>): InspectionTrust {
  if (inspection.trust === 'signed') return { kind: 'signedBy', key: inspection.keyName ?? inspection.keyFingerprint ?? '' };
  return inspection.keyFingerprint === null ? { kind: 'unsigned' } : { kind: 'unknownKey', fingerprint: inspection.keyFingerprint };
}

const sha256Pattern = /^[0-9a-fA-F]{64}$/;

export function isSha256(value: string): boolean {
  return sha256Pattern.test(value.trim());
}

/** The server accepts only https package URLs; the check here only holds the submit back. */
export function isHttpsUrl(value: string): boolean {
  try {
    return new URL(value.trim()).protocol === 'https:';
  } catch {
    return false;
  }
}

type Version = { readonly core: readonly number[]; readonly pre: readonly string[] };

function parseVersion(value: string): Version | null {
  const [main = '', ...pre] = (value.split('+')[0] ?? '').split('-');
  const core = main.split('.').map((part) => (/^\d+$/.test(part) ? Number(part) : Number.NaN));
  if (core.some(Number.isNaN)) return null;
  return { core, pre: pre.length === 0 ? [] : pre.join('-').split('.') };
}

function compareIdentifiers(a: string, b: string): number {
  const numeric = /^\d+$/;
  if (numeric.test(a) && numeric.test(b)) return Number(a) - Number(b);
  if (numeric.test(a)) return -1;
  if (numeric.test(b)) return 1;
  return a < b ? -1 : a > b ? 1 : 0;
}

/** Semantic version precedence (build metadata ignored); `null` when one of them is no version. */
export function compareVersions(a: string, b: string): number | null {
  const left = parseVersion(a);
  const right = parseVersion(b);
  if (left === null || right === null) return null;
  for (let i = 0; i < Math.max(left.core.length, right.core.length); i++) {
    const diff = (left.core[i] ?? 0) - (right.core[i] ?? 0);
    if (diff !== 0) return Math.sign(diff);
  }
  if (left.pre.length === 0 || right.pre.length === 0) return Math.sign(right.pre.length - left.pre.length);
  for (let i = 0; i < Math.min(left.pre.length, right.pre.length); i++) {
    const diff = compareIdentifiers(left.pre[i] ?? '', right.pre[i] ?? '');
    if (diff !== 0) return Math.sign(diff);
  }
  return Math.sign(left.pre.length - right.pre.length);
}

/** How a repository entry relates to the installed addon; only compatible entries can be chosen. */
export type EntryState = 'new' | 'update' | 'installed' | 'pending' | 'older' | 'incompatible';

export function entryState(entry: AddonRepositoryEntryView): EntryState {
  if (!entry.compatible) return 'incompatible';
  if (entry.installedVersion === null) return 'new';
  if (entry.version === entry.installedVersion) return 'installed';
  if (entry.version === entry.pendingVersion) return 'pending';
  return (compareVersions(entry.version, entry.installedVersion) ?? 0) > 0 ? 'update' : 'older';
}

export const entryKey = (entry: Pick<AddonRepositoryEntryView, 'id' | 'version'>) => `${entry.id}@${entry.version}`;
