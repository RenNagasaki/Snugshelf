/** What `web/e2e/helpers.ts` reads from one visible `.icon-button` (D153). */
export type IconButtonRecord = {
  readonly selector: string;
  readonly label: string | null;
  readonly tip: string | null;
  readonly text: string;
  readonly hiddenSvgs: number;
  readonly path: string | null;
  readonly width: number;
  readonly height: number;
};

export const minTarget = 44;

/** One message per broken icon button: name, tooltip, visible text, icon and the 44 px touch target. */
export function iconButtonProblems(records: readonly IconButtonRecord[]): string[] {
  return records.flatMap((record) => {
    const problems: string[] = [];
    const label = record.label?.trim() ?? '';
    if (label === '') problems.push('has no accessible name');
    else if (record.tip === null) problems.push(`name "${label}" has no tooltip (data-tip)`);
    else if (record.label !== record.tip) problems.push(`name "${String(record.label)}" differs from tooltip "${record.tip}"`);
    const text = record.text.trim();
    if (text !== '') problems.push(`shows text "${text}"`);
    if (record.hiddenSvgs !== 1) problems.push(`has ${String(record.hiddenSvgs)} hidden svg instead of 1`);
    else if ((record.path?.trim() ?? '') === '') problems.push('has an empty icon path');
    if (record.width < minTarget || record.height < minTarget) {
      problems.push(`is ${String(record.width)} x ${String(record.height)} px, below ${String(minTarget)} x ${String(minTarget)}`);
    }
    return problems.map((problem) => `${record.selector}: ${problem}`);
  });
}
