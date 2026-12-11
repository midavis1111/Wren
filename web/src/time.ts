/** Wren's times are US Central, whatever zone the machine is set to. */
export const TIME_ZONE = 'America/Chicago';

const clock = new Intl.DateTimeFormat('en-US', { hour: 'numeric', minute: '2-digit', timeZone: TIME_ZONE });

/** An exact clock time in Central, marked as such: "2:45 PM CT". */
export function formatClock(date: Date): string {
  return `${clock.format(date)} CT`;
}

/** A clock time in Central, without the zone, where the line is short: "8:15 AM". */
export function formatTime(date: Date): string {
  return clock.format(date);
}

/** How long ago, "12 sec", "5 min" or "2 h 7 min". Negative ages read as zero. */
export function formatAge(milliseconds: number): string {
  const seconds = Math.max(0, Math.floor(milliseconds / 1000));
  if (seconds < 60) return `${seconds} sec`;
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest === 0 ? `${hours} h` : `${hours} h ${rest} min`;
}
