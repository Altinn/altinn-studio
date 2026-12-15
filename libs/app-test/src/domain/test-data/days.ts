const DAY = 24 * 60 * 60 * 1000;

/** Today as `YYYY-MM-DD`. */
export const todayIso = () => new Date().toISOString().slice(0, 10);

/** The year before the day's, which a report for a finished year is about. */
export const lastYear = (today: string) => String(Number(today.slice(0, 4)) - 1);

/** The date `days` after the day, as `YYYY-MM-DD`. */
export function shifted(day: string, days: number): string {
  return new Date(Date.parse(`${day}T00:00:00Z`) + days * DAY).toISOString().slice(0, 10);
}
