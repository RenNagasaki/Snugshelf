/**
 * Einziger Zugang zu Secure-Context-APIs (D36, ARCHITECTURE §8). Die WebUI muss auch unter
 * http://<LAN-IP> voll funktionieren, deshalb hat jede Funktion hier einen Fallback.
 * Außerhalb dieser Datei verbietet ESLint die APIs (eslint.secure-context.js).
 */

/** true unter HTTPS oder localhost. Ohne Secure Context zeigt die WebUI Admins ein Banner. */
export function hasSecureContext(): boolean {
  return globalThis.isSecureContext;
}

/** UUID v4. Ohne Secure Context fehlt crypto.randomUUID(), crypto.getRandomValues() gibt es immer. */
export function randomId(): string {
  if (hasSecureContext() && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  bytes[6] = ((bytes[6] ?? 0) & 0x0f) | 0x40;
  bytes[8] = ((bytes[8] ?? 0) & 0x3f) | 0x80;
  const hex = Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/**
 * Führt fn unter einem Web Lock aus (exklusiv über alle Tabs dieses Browsers).
 * Ohne Web Locks läuft fn unserialisiert; der Aufrufer muss damit umgehen können (§7, Refresh mit Reuse-Intervall).
 */
export async function withLock<T>(name: string, fn: () => Promise<T>): Promise<T> {
  if (hasSecureContext() && 'locks' in navigator) {
    return navigator.locks.request(name, fn);
  }
  return fn();
}

/**
 * Hält ein Web Lock, solange fn läuft (Führung über alle Tabs, z. B. der eine SSE-Stream je Browser, §7).
 * Wartende Tabs stehen in der Schlange des Browsers und übernehmen, sobald der Halter schließt.
 * Gibt false zurück, wenn es keine Web Locks gibt; dann entscheidet der Aufrufer selbst (je sichtbarem Tab).
 * Ein Abbruch über signal beendet das Warten; ein laufendes fn beendet der Aufrufer über dasselbe Signal.
 */
export function holdLock(name: string, signal: AbortSignal, fn: () => Promise<void>): boolean {
  if (!hasLocks()) return false;
  navigator.locks.request(name, { signal }, fn).catch((error: unknown) => {
    if (!signal.aborted) console.error('snugshelf: web lock failed', error);
  });
  return true;
}

/** true, wenn Web Locks verfügbar sind (z. B. ein SSE-Stream je Browser statt je Tab). */
export function hasLocks(): boolean {
  return hasSecureContext() && 'locks' in navigator;
}

/**
 * Kopiert Text in die Zwischenablage. false heißt: nicht möglich, die UI zeigt dann ein markiertes
 * Textfeld mit dem Hinweis „Strg+C“.
 */
export async function copyText(text: string): Promise<boolean> {
  if (!hasSecureContext() || !('clipboard' in navigator)) return false;
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    return false;
  }
}
