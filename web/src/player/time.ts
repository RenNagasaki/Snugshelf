import { ticksPerSecond } from '../ui/format';

/** Position in Ticks als `m:ss` bzw. `h:mm:ss` (Admin „Aktivität“). */
export function formatTicks(ticks: number | string): string {
  const total = Math.max(0, Math.floor(Number(ticks) / ticksPerSecond));
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const seconds = String(total % 60).padStart(2, '0');
  return hours > 0 ? `${String(hours)}:${String(minutes).padStart(2, '0')}:${seconds}` : `${String(minutes)}:${seconds}`;
}
