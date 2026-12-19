/** Draws one int32; `crypto.getRandomValues` also exists outside a secure context (plain http on the LAN). */
export type SeedSource = () => number;

const cryptoSource: SeedSource = () => crypto.getRandomValues(new Int32Array(1))[0] ?? 0;

let source: SeedSource = cryptoSource;
let seed: number | undefined;

/**
 * Seed of the random home carousel (D152): drawn once per document load, then sent with every `GET /home`, so a
 * refetch after an item event keeps the selection and a reload draws a new one.
 */
export function homeSeed(): number {
  seed ??= source();
  return seed;
}

/** Reshuffle in the carousel: draws a new seed for this document from the same source, other devices keep theirs. */
export function redrawHomeSeed(): number {
  seed = source();
  return seed;
}

/** Tests: the next `homeSeed()` draws from `next`. */
export function setHomeSeedSource(next: SeedSource): void {
  source = next;
  seed = undefined;
}

/** Tests: back to the crypto source, nothing drawn yet. */
export function resetHomeSeed(): void {
  setHomeSeedSource(cryptoSource);
}
