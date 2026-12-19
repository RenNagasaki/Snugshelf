/**
 * Codes aus Einladungs- und Reset-Links (ARCHITECTURE §7 „User-Lebenszyklus“): Der Link trägt den Code im
 * Fragment (/#/invite?code=…, /#/reset?code=…), damit er nie Server, Proxy-Log oder Referer erreicht. Beim Start
 * liest die SPA ihn dort, hält ihn nur im Speicher und ersetzt die Adresse durch /invite bzw. /reset.
 * The device code flow links the same way to /#/link?code=... and /#/link (D138), replaced by /link.
 */
export type CodeKind = 'invite' | 'reset' | 'link';

export interface CodeFragment {
  readonly kind: CodeKind;
  readonly code: string;
}

export function parseCodeFragment(hash: string): CodeFragment | undefined {
  const match = /^#\/(invite|reset|link)\?(.*)$/.exec(hash);
  if (match === null) return undefined;
  const code = new URLSearchParams(match[2]).get('code')?.trim();
  if (code === undefined || code === '') return undefined;
  return { kind: match[1] as CodeKind, code };
}

/** Link für Einladung oder Reset. origin + baseUrl ist die Adresse, unter der der Admin die WebUI gerade nutzt. */
export function codeLink(origin: string, baseUrl: string, kind: CodeKind, code: string): string {
  return `${origin}${baseUrl}/#/${kind}?code=${encodeURIComponent(code)}`;
}

const pending = new Map<CodeKind, string>();

export function setPendingCode(fragment: CodeFragment): void {
  pending.set(fragment.kind, fragment.code);
}

export function peekPendingCode(kind: CodeKind): string {
  return pending.get(kind) ?? '';
}

export function clearPendingCode(kind: CodeKind): void {
  pending.delete(kind);
}

/** Beim Start: Code aus dem Fragment übernehmen und die Adresse ohne Code ersetzen. Rückgabe: Ziel-Route. */
export function takeCodeFromLocation(location: Location, history: History, baseUrl: string): CodeKind | undefined {
  const fragment = parseCodeFragment(location.hash);
  if (fragment === undefined) {
    // verificationUri of the device code flow carries no code (D138).
    if (!/^#\/link\/?$/.test(location.hash)) return undefined;
    history.replaceState(null, '', `${baseUrl}/link`);
    return 'link';
  }
  setPendingCode(fragment);
  history.replaceState(null, '', `${baseUrl}/${fragment.kind}`);
  return fragment.kind;
}
