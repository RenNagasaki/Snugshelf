import { useId, type ButtonHTMLAttributes, type ReactNode } from 'react';

const classes = (...names: readonly (string | false | undefined)[]) => names.filter(Boolean).join(' ');

/** Kopf einer Seite: Überschrift (`h2`, die Marke ist `h1`), darüber eine Zeile Einordnung, darunter ein Satz, rechts Knöpfe. */
export function PageHeader({
  title,
  id,
  eyebrow,
  lead,
  actions,
}: {
  readonly title: ReactNode;
  /** `id` der Überschrift, wenn ein Bereich (`aria-labelledby`) sie als Namen nimmt. */
  readonly id?: string;
  readonly eyebrow?: ReactNode;
  readonly lead?: ReactNode;
  readonly actions?: ReactNode;
}) {
  return (
    <header className="page-head">
      <div className="page-head-text">
        {eyebrow !== undefined && <p className="eyebrow">{eyebrow}</p>}
        <h2 id={id} className="page-title">
          {title}
        </h2>
        {lead !== undefined && <p className="page-lead">{lead}</p>}
      </div>
      {actions !== undefined && <div className="actions">{actions}</div>}
    </header>
  );
}

/** Fläche mit Rahmen; mit `title` eine Überschrift (`h3`, Ebene über `level`) und rechts daneben `actions`. */
export function Card({
  title,
  eyebrow,
  actions,
  level = 3,
  wide = false,
  className,
  children,
}: {
  readonly title?: ReactNode;
  readonly eyebrow?: ReactNode;
  readonly actions?: ReactNode;
  readonly level?: 2 | 3 | 4;
  readonly wide?: boolean;
  readonly className?: string;
  readonly children?: ReactNode;
}) {
  const Heading = `h${String(level)}` as 'h2' | 'h3' | 'h4';
  return (
    <div className={classes('card', wide && 'card-wide', className)}>
      {(title !== undefined || actions !== undefined) && (
        <div className="card-head">
          <div>
            {eyebrow !== undefined && <p className="eyebrow">{eyebrow}</p>}
            {title !== undefined && <Heading>{title}</Heading>}
          </div>
          {actions !== undefined && <div className="actions">{actions}</div>}
        </div>
      )}
      {children}
    </div>
  );
}

export type TagTone = 'ok' | 'warn' | 'live' | 'danger' | 'info';

/** Kurzer Status als Marke (Läuft, Fehler, Neu); die Farbe trägt nie allein die Bedeutung, der Text sagt sie. */
export function Tag({ tone, children }: { readonly tone?: TagTone; readonly children: ReactNode }) {
  return <span className={classes('tag', tone)}>{children}</span>;
}

/** Fortschritt in Prozent als natives `<progress>` mit Namen für Screenreader. */
export function ProgressBar({ percent, label, className }: { readonly percent: number; readonly label: string; readonly className?: string }) {
  return <progress className={className} max={100} value={percent} aria-label={label} />;
}

type ToggleButtonProps = {
  readonly pressed: boolean;
  readonly onPressedChange: (pressed: boolean) => void;
} & Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'onClick' | 'type' | 'aria-pressed'>;

/** Knopf, der einen Zustand an- und ausschaltet (Gesehen, Merkregal): an = helle Fläche. */
export function ToggleButton({ pressed, onPressedChange, className, ...button }: ToggleButtonProps) {
  return (
    <button
      {...button}
      type="button"
      className={classes('toggle', className)}
      aria-pressed={pressed}
      onClick={() => {
        onPressedChange(!pressed);
      }}
    />
  );
}

/**
 * Schalter für eine Einstellung an/aus: Zeile mit Text links und Schalter rechts, die ganze Zeile ist die Klickfläche.
 * Natives Kontrollkästchen mit `role="switch"`, Mehrfachauswahl (Bibliotheken, Zeilen) bleibt ein Kontrollkästchen.
 */
export function Switch({
  label,
  hint,
  checked,
  onChange,
  disabled,
}: {
  readonly label: ReactNode;
  readonly hint?: ReactNode;
  readonly checked: boolean;
  readonly onChange: (checked: boolean) => void;
  readonly disabled?: boolean;
}) {
  const id = useId();
  const labelId = `${id}-label`;
  const hintId = `${id}-hint`;
  return (
    <label className="switch-row">
      <span className="switch-text">
        <span id={labelId} className="switch-label">
          {label}
        </span>
        {hint !== undefined && (
          <span id={hintId} className="hint">
            {hint}
          </span>
        )}
      </span>
      <input
        type="checkbox"
        role="switch"
        className="switch"
        checked={checked}
        disabled={disabled}
        aria-labelledby={labelId}
        aria-describedby={hint === undefined ? undefined : hintId}
        onChange={(e) => {
          onChange(e.target.checked);
        }}
      />
    </label>
  );
}
