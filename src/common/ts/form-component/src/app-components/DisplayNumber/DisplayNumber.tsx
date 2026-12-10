import { numericFormatter, patternFormatter } from 'react-number-format';
import type { NumericFormatProps, PatternFormatProps } from 'react-number-format';

import classes from './DisplayNumber.module.css';

export type DisplayNumberProps = {
  value: number;
  /** Shown instead of the value when it is NaN */
  notANumberText?: string;
  formatting?: { number?: NumericFormatProps | PatternFormatProps };
  iconUrl?: string;
  iconAltText?: string;
  labelId?: string;
};

export function DisplayNumber({
  value,
  notANumberText,
  formatting,
  iconUrl,
  iconAltText,
  labelId,
}: DisplayNumberProps) {
  const displayData = isNaN(value)
    ? notANumberText
    : formatting?.number
      ? formatNumericText(value.toString(), formatting.number)
      : value;

  return (
    <>
      {iconUrl && (
        <img
          src={iconUrl}
          className={classes.icon}
          alt={iconAltText ?? ''}
          aria-hidden={iconAltText ? undefined : true}
        />
      )}
      <span aria-labelledby={labelId}>{displayData}</span>
    </>
  );
}

const isPatternFormat = (
  numberFormat: NumericFormatProps | PatternFormatProps,
): numberFormat is PatternFormatProps =>
  'format' in numberFormat && numberFormat.format !== undefined;

const isNumericFormat = (
  numberFormat: NumericFormatProps | PatternFormatProps,
): numberFormat is NumericFormatProps =>
  !('format' in numberFormat) || numberFormat.format === undefined;

const formatNumericText = (text: string, format?: NumericFormatProps | PatternFormatProps) => {
  if (format && isNumericFormat(format)) {
    return numericFormatter(text, format);
  } else if (format && isPatternFormat(format)) {
    return patternFormatter(text, format);
  } else {
    return text;
  }
};
