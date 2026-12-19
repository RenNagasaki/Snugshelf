import { useId, useState, type KeyboardEvent, type PointerEvent, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import './charts.css';

/** Eine Linie: Werte in der Reihenfolge der Zeitpunkte, `null` = keine Messung (Lücke). `tone` 1 bis 3 = Farbe. */
export interface ChartSeries {
  readonly key: string;
  readonly label: string;
  readonly values: readonly (number | null)[];
  readonly tone: 1 | 2 | 3;
}

export interface LineChartProps {
  readonly title: string;
  /** Zeile unter dem Titel, z. B. die Grenze. */
  readonly subtitle?: ReactNode;
  readonly series: readonly ChartSeries[];
  /** Zeitpunkte (ISO) zu den Werten. */
  readonly times: readonly string[];
  /** Plätze auf der x-Achse: die neueste Messung steht rechts, ein kurzer Verlauf beginnt weiter rechts. */
  readonly capacity: number;
  readonly intervalSeconds: number;
  readonly max: number;
  readonly format: (value: number) => string;
}

const width = 600;
const height = 160;

/** Geplanter x-Wert einer Messung `index` von `count`: rechtsbündig auf `capacity` Plätzen. */
export function chartX(index: number, count: number, capacity: number): number {
  const slot = capacity - count + index;
  return capacity <= 1 ? width : (slot / (capacity - 1)) * width;
}

/** SVG-Pfad einer Linie, unterbrochen an `null`. Werte über `max` liegen am oberen Rand. */
export function linePath(values: readonly (number | null)[], capacity: number, max: number): string {
  const parts: string[] = [];
  let open = false;
  values.forEach((value, index) => {
    if (value == null) {
      open = false;
      return;
    }
    const x = chartX(index, values.length, capacity);
    const y = height - (Math.min(Math.max(value, 0), max) / max) * height;
    parts.push(`${open ? 'L' : 'M'}${x.toFixed(1)},${y.toFixed(1)}`);
    open = true;
  });
  return parts.join(' ');
}

/** Fläche unter einer einzelnen Linie (nur ohne Lücken). */
function areaPath(values: readonly (number | null)[], capacity: number, max: number): string | null {
  if (values.length < 2 || values.some((v) => v == null)) return null;
  const first = chartX(0, values.length, capacity).toFixed(1);
  return `${linePath(values, capacity, max)} L${String(width)},${String(height)} L${first},${String(height)} Z`;
}

/**
 * Liniendiagramm für Live-Werte (Admin-Dashboard, D118): eine Achse, dünne Linien, Raster nur bei 0, 50 und 100 %.
 * Legende mit Wert je Linie zeigt die neueste Messung oder die unter Zeiger bzw. Pfeiltasten (Fadenkreuz). Keine
 * Inline-Styles (CSP): Größe und Farben kommen aus `charts.css`.
 */
export function LineChart({ title, subtitle, series, times, capacity, intervalSeconds, max, format }: LineChartProps) {
  const { t, i18n } = useTranslation();
  const [hover, setHover] = useState<number | null>(null);
  const titleId = useId();
  const count = times.length;
  const index = hover ?? count - 1;
  const at = index >= 0 ? times[index] : undefined;
  const valueAt = (s: ChartSeries) => (index >= 0 ? (s.values[index] ?? null) : null);
  const shown = (value: number | null) => (value == null ? '–' : format(value));
  const summary = series.map((s) => `${s.label} ${shown(valueAt(s))}`).join(', ');
  const minutes = Math.round((capacity * intervalSeconds) / 60);
  const only = series.length === 1 ? series[0] : undefined;
  const onlyArea = only === undefined ? null : areaPath(only.values, capacity, max);
  const area = only !== undefined && onlyArea !== null ? { tone: only.tone, d: onlyArea } : null;

  const pick = (event: PointerEvent<SVGSVGElement>) => {
    if (count === 0) return;
    const box = event.currentTarget.getBoundingClientRect();
    if (box.width <= 0) return;
    const slot = Math.round(((event.clientX - box.left) / box.width) * (capacity - 1));
    setHover(Math.min(count - 1, Math.max(0, slot - (capacity - count))));
  };
  const keys = (event: KeyboardEvent<SVGSVGElement>) => {
    if (count === 0) return;
    const current = hover ?? count - 1;
    const next = { ArrowLeft: current - 1, ArrowRight: current + 1, Home: 0, End: count - 1 }[event.key];
    if (next === undefined) {
      if (event.key === 'Escape') setHover(null);
      return;
    }
    event.preventDefault();
    setHover(Math.min(count - 1, Math.max(0, next)));
  };

  return (
    <figure className="card chart" aria-labelledby={titleId}>
      <figcaption>
        <h3 id={titleId}>{title}</h3>
        {subtitle !== undefined && <span className="chart-sub">{subtitle}</span>}
      </figcaption>
      <ul className="chart-legend">
        {series.map((s) => (
          <li key={s.key}>
            <span className={`chart-swatch chart-tone-${String(s.tone)}`} aria-hidden="true" />
            {s.label}
            <strong>{shown(valueAt(s))}</strong>
          </li>
        ))}
        <li className="chart-when">{hover === null || at === undefined ? t('charts.now') : new Date(at).toLocaleTimeString(i18n.language)}</li>
      </ul>
      <div className="chart-plot">
        <span className="chart-max">{format(max)}</span>
        <svg
          viewBox={`0 0 ${String(width)} ${String(height)}`}
          preserveAspectRatio="none"
          role="img"
          aria-label={t('charts.label', { title, summary })}
          tabIndex={0}
          onPointerMove={pick}
          onPointerLeave={() => {
            setHover(null);
          }}
          onKeyDown={keys}
          onBlur={() => {
            setHover(null);
          }}
        >
          {[0, 0.5, 1].map((f) => (
            <line key={f} className="chart-grid" x1={0} x2={width} y1={height * f} y2={height * f} vectorEffect="non-scaling-stroke" />
          ))}
          {area !== null && <path className={`chart-area chart-tone-${String(area.tone)}`} d={area.d} />}
          {series.map((s) => (
            <path key={s.key} className={`chart-line chart-tone-${String(s.tone)}`} d={linePath(s.values, capacity, max)} vectorEffect="non-scaling-stroke" />
          ))}
          {hover !== null && (
            <line
              className="chart-cursor"
              x1={chartX(hover, count, capacity)}
              x2={chartX(hover, count, capacity)}
              y1={0}
              y2={height}
              vectorEffect="non-scaling-stroke"
            />
          )}
        </svg>
        <div className="chart-axis" aria-hidden="true">
          <span>{t('charts.minutesAgo', { count: minutes })}</span>
          <span>{t('charts.now')}</span>
        </div>
      </div>
      {count === 0 && <p className="chart-empty">{t('charts.empty')}</p>}
    </figure>
  );
}
