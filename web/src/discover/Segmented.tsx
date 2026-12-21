export interface SegmentedOption {
  readonly key: string;
  readonly label: string;
  readonly pressed: boolean;
  readonly onSelect: () => void;
}

/** One row of filter pills (`aria-pressed`), named by `label`; used for providers, groups, kinds and lists. */
export function Segmented({ label, options }: { readonly label: string; readonly options: readonly SegmentedOption[] }) {
  return (
    <div className="segmented" role="group" aria-label={label}>
      {options.map((o) => (
        <button key={o.key} type="button" aria-pressed={o.pressed} onClick={o.onSelect}>
          {o.label}
        </button>
      ))}
    </div>
  );
}
