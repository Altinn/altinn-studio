/**
 * Number formatting as app-frontend's Input and formatNumber do it, which follows react-number-format's
 * numericFormatter and patternFormatter, with currency and unit separators from Intl.
 */
export interface NumberFormat {
  thousandSeparator?: string | boolean;
  decimalSeparator?: string;
  decimalScale?: number;
  fixedDecimalScale?: boolean;
  allowNegative?: boolean;
  thousandsGroupStyle?: 'thousand' | 'lakh' | 'wan';
  prefix?: string;
  suffix?: string;
  format?: string;
  mask?: string | string[];
  patternChar?: string;
}

export interface Formatting {
  currency?: string;
  unit?: string;
  position?: 'prefix' | 'suffix';
  number?: NumberFormat;
}

const NYNORSK = 'nn';
const BOKMAL = 'nb';

export function formatNumber(
  text: string,
  formatting: Formatting | undefined,
  language: string,
): string {
  const format = numberFormatFor(formatting, text, language);
  if (!format) {
    return text;
  }
  return format.format === undefined ? formatNumeric(text, format) : formatPattern(text, format);
}

function numberFormatFor(
  formatting: Formatting | undefined,
  text: string,
  language: string,
): NumberFormat | undefined {
  if (!formatting?.currency && !formatting?.unit) {
    return formatting?.number;
  }
  return { ...intlParts(formatting, text, language), ...formatting.number };
}

function intlParts(
  { currency, unit, position }: Formatting,
  text: string,
  language: string,
): NumberFormat {
  const options: Intl.NumberFormatOptions = currency
    ? { style: 'currency', currency }
    : { style: 'unit', unit };
  const nynorskSupported = Intl.NumberFormat.supportedLocalesOf([NYNORSK, 'nn-NO']).length > 0;
  const locale = language.includes(NYNORSK) && !nynorskSupported ? BOKMAL : language || BOKMAL;
  const result: NumberFormat = {};
  for (const part of new Intl.NumberFormat(locale, options).formatToParts(parseFloat(text))) {
    if (part.type === 'group') {
      result.thousandSeparator = part.value;
    } else if (part.type === 'decimal') {
      result.decimalSeparator = part.value;
    } else if (part.type === 'currency') {
      Object.assign(
        result,
        position === 'suffix' ? { suffix: ` ${part.value}` } : { prefix: `${part.value} ` },
      );
    } else if (part.type === 'unit') {
      Object.assign(
        result,
        position === 'prefix' ? { prefix: `${part.value} ` } : { suffix: ` ${part.value}` },
      );
    }
  }
  return result;
}

const groupPatterns = {
  thousand: /(\d)(?=(\d{3})+(?!\d))/g,
  lakh: /(\d+?)(?=(\d\d)+(\d)(?!\d))(\.\d+)?/g,
  wan: /(\d)(?=(\d{4})+(?!\d))/g,
};

function groupThousands(
  digits: string,
  separator: string,
  style: NumberFormat['thousandsGroupStyle'],
): string {
  const firstSignificant = digits.search(/[1-9]/);
  const index = firstSignificant === -1 ? digits.length : firstSignificant;
  return (
    digits.slice(0, index) +
    digits.slice(index).replace(groupPatterns[style ?? 'thousand'], `$1${separator}`)
  );
}

function limitToScale(decimals: string, scale: number, fixed: boolean): string {
  return Array.from({ length: scale }, (_, index) => decimals[index] ?? (fixed ? '0' : '')).join(
    '',
  );
}

function formatNumeric(text: string, format: NumberFormat): string {
  if (text === '' || text === '-') {
    return text;
  }
  const {
    decimalScale,
    fixedDecimalScale,
    prefix = '',
    suffix = '',
    allowNegative = true,
  } = format;
  const thousandSeparator = format.thousandSeparator === true ? ',' : format.thousandSeparator;
  const decimalSeparator = format.decimalSeparator ?? '.';
  const keepsSeparator =
    (decimalScale !== 0 && text.includes('.')) || Boolean(decimalScale && fixedDecimalScale);
  const isNegative = text.startsWith('-') && allowNegative;
  const [integer, decimals = ''] = text.replace('-', '').split('.');

  const limitedDecimals =
    decimalScale === undefined
      ? decimals
      : limitToScale(decimals, decimalScale, Boolean(fixedDecimalScale));
  const grouped = thousandSeparator
    ? groupThousands(integer, thousandSeparator, format.thousandsGroupStyle)
    : integer;
  const separator = keepsSeparator ? decimalSeparator : '';
  return `${isNegative ? '-' : ''}${prefix}${grouped}${separator}${limitedDecimals}${suffix}`;
}

function formatPattern(text: string, format: NumberFormat): string {
  const patternChar = format.patternChar ?? '#';
  const mask = format.mask ?? ' ';
  let slot = 0;
  return [...format.format!]
    .map((char) => {
      if (char !== patternChar) {
        return char;
      }
      const filled = text[slot] ?? (typeof mask === 'string' ? mask : (mask[slot] ?? ' '));
      slot += 1;
      return filled;
    })
    .join('');
}
