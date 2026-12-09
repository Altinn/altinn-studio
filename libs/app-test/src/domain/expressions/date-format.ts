type TokenOptions = Intl.DateTimeFormatOptions & { part: Intl.DateTimeFormatPartTypes };

const era = (style: 'short' | 'long' | 'narrow'): TokenOptions => ({ era: style, part: 'era' });
const year = (style: 'numeric' | '2-digit'): TokenOptions => ({ year: style, part: 'year' });
const month = (style: 'numeric' | '2-digit' | 'short' | 'long' | 'narrow'): TokenOptions => ({
  month: style,
  part: 'month',
});
const day = (style: 'numeric' | '2-digit'): TokenOptions => ({ day: style, part: 'day' });
const weekday = (style: 'short' | 'long' | 'narrow'): TokenOptions => ({
  weekday: style,
  part: 'weekday',
});
const hour = (style: 'numeric' | '2-digit', hourCycle: 'h12' | 'h23'): TokenOptions => ({
  hour: style,
  hourCycle,
  part: 'hour',
});

/** The Unicode date tokens app-frontend's formatDate supports, and the Intl options that render each. */
const tokens: Record<string, TokenOptions> = {
  G: era('short'),
  GG: era('short'),
  GGG: era('short'),
  GGGG: era('long'),
  GGGGG: era('narrow'),
  y: year('numeric'),
  yy: year('2-digit'),
  yyy: year('numeric'),
  yyyy: year('numeric'),
  u: year('numeric'),
  uu: year('numeric'),
  uuu: year('numeric'),
  uuuu: year('numeric'),
  M: month('numeric'),
  MM: month('2-digit'),
  MMM: month('short'),
  MMMM: month('long'),
  MMMMM: month('narrow'),
  d: day('numeric'),
  dd: day('2-digit'),
  E: weekday('short'),
  EE: weekday('short'),
  EEE: weekday('short'),
  EEEE: weekday('long'),
  EEEEE: weekday('narrow'),
  a: { hour12: true, hour: '2-digit', part: 'dayPeriod' },
  h: hour('numeric', 'h12'),
  hh: hour('2-digit', 'h12'),
  H: hour('numeric', 'h23'),
  HH: hour('2-digit', 'h23'),
  m: { minute: 'numeric', part: 'minute' },
  mm: { minute: '2-digit', part: 'minute' },
  s: { second: 'numeric', part: 'second' },
  ss: { second: '2-digit', part: 'second' },
  S: { fractionalSecondDigits: 1, part: 'fractionalSecond' },
  SS: { fractionalSecondDigits: 2, part: 'fractionalSecond' },
  SSS: { fractionalSecondDigits: 3, part: 'fractionalSecond' },
};

const separators = /[^a-zA-Z0-9]+/g;
const PADDED_TOKENS = ['hh', 'HH', 'mm', 'ss', 'yyy', 'yyyy'];

export interface DayPeriodTexts {
  am: string;
  pm: string;
}

export class UnsupportedDateToken extends Error {}

/** Formats a date with a Unicode pattern, such as `dd.MM.yyyy`, as app-frontend's formatDate does. */
export function formatDate(
  date: Date,
  locale: string,
  pattern: string | undefined,
  dayPeriods: DayPeriodTexts,
): string {
  if (!pattern) {
    return new Intl.DateTimeFormat(locale, { dateStyle: 'short' }).format(date);
  }
  const words = pattern.split(separators);
  const between = pattern.match(separators) ?? [];
  return words
    .map((token, index) => formatToken(token, date, locale, dayPeriods) + (between[index] ?? ''))
    .join('');
}

function formatToken(
  token: string,
  date: Date,
  locale: string,
  dayPeriods: DayPeriodTexts,
): string {
  const options = tokens[token];
  if (!options) {
    throw new UnsupportedDateToken(token);
  }
  const { part, ...intlOptions } = options;
  const value = new Intl.DateTimeFormat(token === 'a' ? 'en' : locale, intlOptions)
    .formatToParts(date)
    .find((candidate) => candidate.type === part)?.value;
  return value === undefined ? 'undefined' : adjust(token, value, date, dayPeriods);
}

function adjust(token: string, value: string, date: Date, dayPeriods: DayPeriodTexts): string {
  if (token === 'h' || token === 'H') {
    return value.replace(/^0/, '');
  }
  if (PADDED_TOKENS.includes(token)) {
    return value.padStart(token.length, '0');
  }
  if (token.startsWith('u')) {
    return date.getUTCFullYear() < 0
      ? `-${(parseInt(value) - 1).toString().padStart(token.length, '0')}`
      : value.padStart(token.length, '0');
  }
  if (['E', 'EE', 'EEE'].includes(token)) {
    return value.replace(/\.$/, '');
  }
  if (token === 'a') {
    return value === 'AM' ? dayPeriods.am : dayPeriods.pm;
  }
  return value;
}
