const marker = '\u0000';

/**
 * Visually hidden text; its outer spaces stay plain text nodes, because accessible name computation trims the text
 * of each element.
 */
export function Hidden({ text }: { readonly text: string }) {
  const trimmed = text.trim();
  if (trimmed === '') return text === '' ? null : <>{' '}</>;
  return (
    <>
      {text.startsWith(trimmed) ? null : ' '}
      <span className="sr-only">{trimmed}</span>
      {text.endsWith(trimmed) ? null : ' '}
    </>
  );
}

/**
 * Only `visible` shows; the accessible name is the whole translated sentence. `translate` gets a marker for the
 * visible part, so each language keeps its own word order ("Edit X", "X bearbeiten").
 */
export function VisiblePart({ translate, visible }: { readonly translate: (value: string) => string; readonly visible: string }) {
  const [before = '', after = ''] = translate(marker).split(marker);
  return (
    <>
      <Hidden text={before} />
      {visible}
      <Hidden text={after} />
    </>
  );
}
