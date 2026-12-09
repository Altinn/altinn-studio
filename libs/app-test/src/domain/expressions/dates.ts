import { ExpressionError } from './values.ts';

export interface ExpressionDate {
  readonly date: Date;
  readonly timeZone: 'utc' | 'local' | string;
}

// Only plain ISO 8601 and the format .NET serializes DateTime to, so that the backend can parse the same dates.
const datePattern =
  /^(\d{4})-(\d{2})-(\d{2})(?:[ T](\d{2}):(\d{2})(?::(\d{2})(?:\.(\d{1,9}))?)?(Z|[+-]\d{2}:\d{2})?)?$/;

const HOURS_IN_DAY = 24;

export function parseDate(text: string): ExpressionDate | null {
  const raw = text.toUpperCase();
  const match = datePattern.exec(raw);
  if (!match) {
    if (raw.trim() !== '') {
      throw new ExpressionError(`Unable to parse date "${raw}": Unknown format`);
    }
    return null;
  }

  const [, year, month, day, hours = '0', minutes = '0', seconds = '0', fraction = '', zone] =
    match;
  const time = { hours: Number(hours), minutes: Number(minutes), seconds: Number(seconds) };
  if (
    !isValidCalendarDate(Number(year), Number(month), Number(day)) ||
    !isValidTime(time) ||
    !isValidZone(zone)
  ) {
    throw new ExpressionError(
      `Unable to parse date "${raw}": Format was recognized, but the date/time is invalid`,
    );
  }

  const milliseconds = Number(fraction.slice(0, 3).padEnd(3, '0'));
  const fields = [
    Number(year),
    Number(month) - 1,
    Number(day),
    time.hours,
    time.minutes,
    time.seconds,
    milliseconds,
  ] as const;
  const date = zone ? new Date(utcTime(fields) - offsetMinutes(zone) * 60_000) : localDate(fields);
  return { date, timeZone: zoneName(zone) };
}

function isValidCalendarDate(year: number, month: number, day: number): boolean {
  return month >= 1 && month <= 12 && day >= 1 && day <= daysInMonth(year, month);
}

const daysInMonth = (year: number, month: number) =>
  new Date(Date.UTC(year, month, 0)).getUTCDate();

function isValidTime({
  hours,
  minutes,
  seconds,
}: {
  hours: number;
  minutes: number;
  seconds: number;
}): boolean {
  if (hours === HOURS_IN_DAY) {
    return minutes === 0 && seconds === 0;
  }
  return hours < HOURS_IN_DAY && minutes < 60 && seconds < 60;
}

const isValidZone = (zone: string | undefined) =>
  !zone ||
  zone === 'Z' ||
  (Number(zone.slice(1, 3)) < HOURS_IN_DAY && Number(zone.slice(4, 6)) < 60);

function zoneName(zone: string | undefined): string {
  if (!zone) {
    return 'local';
  }
  return zone === 'Z' || zone === '+00:00' || zone === '-00:00' ? 'utc' : zone;
}

function offsetMinutes(zone: string): number {
  if (zone === 'Z') {
    return 0;
  }
  const sign = zone.startsWith('-') ? -1 : 1;
  return sign * (Number(zone.slice(1, 3)) * 60 + Number(zone.slice(4, 6)));
}

type DateFields = readonly [number, number, number, number, number, number, number];

function utcTime(fields: DateFields): number {
  const date = new Date(Date.UTC(2000, 0, 1));
  date.setUTCFullYear(fields[0], fields[1], fields[2]);
  date.setUTCHours(fields[3], fields[4], fields[5], fields[6]);
  return date.getTime();
}

function localDate(fields: DateFields): Date {
  const date = new Date(2000, 0, 1);
  date.setFullYear(fields[0], fields[1], fields[2]);
  date.setHours(fields[3], fields[4], fields[5], fields[6]);
  return date;
}
