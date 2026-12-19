import { ticksPerSecond } from '../ui/format';
import { formatClock } from './mediaState';

/** Position in Ticks als `m:ss` bzw. `h:mm:ss` (Admin „Aktivität“). */
export function formatTicks(ticks: number | string): string {
  return formatClock(Number(ticks) / ticksPerSecond);
}
