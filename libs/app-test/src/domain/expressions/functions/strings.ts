import type { Implementation } from '../evaluate.ts';
import { ExpressionError } from '../values.ts';

type Text = string | null;

/** A string function that returns `whenNull` instead of calling `body` when any argument is null. */
const nullSafe =
  <T>(whenNull: T, body: (...args: string[]) => T): Implementation =>
  (_, ...args) =>
    (args.some((arg) => arg === null) ? whenNull : body(...(args as string[]))) as never;

const escapeRegExp = (text: string) =>
  text.replace(/[|\\{}()[\]^$+*?.]/g, '\\$&').replace(/-/g, '\\x2d');

export const stringFunctions: Record<string, Implementation> = {
  concat: (_, ...parts) => parts.map((part) => part ?? '').join(''),
  contains: nullSafe(false, (text, part) => text.includes(part)),
  notContains: nullSafe(true, (text, part) => !text.includes(part)),
  startsWith: nullSafe(false, (text, part) => text.startsWith(part)),
  endsWith: nullSafe(false, (text, part) => text.endsWith(part)),
  commaContains: nullSafe(false, (list, item) =>
    list
      .split(',')
      .map((part) => part.trim())
      .includes(item),
  ),
  lowerCase: nullSafe(null, (text) => text.toLowerCase()),
  upperCase: nullSafe(null, (text) => text.toUpperCase()),
  upperCaseFirst: nullSafe(null, (text) => text.charAt(0).toUpperCase() + text.slice(1)),
  lowerCaseFirst: nullSafe(null, (text) => text.charAt(0).toLowerCase() + text.slice(1)),
  stringLength: (_, text) => (text as Text)?.length ?? 0,
  stringReplace: (_, text, search, replacement) =>
    text && search
      ? (text as string).replace(
          new RegExp(escapeRegExp(search as string), 'g'),
          (replacement as Text) ?? '',
        )
      : null,
  stringIndexOf: (_, text, search) => {
    const index = text && search ? (text as string).indexOf(search as string) : -1;
    return index === -1 ? null : index;
  },
  stringSlice: (_, text, start, end) => {
    if (start === null || end === null) {
      throw new ExpressionError(
        'Start/end index cannot be null (if you used an expression like stringIndexOf here, make sure to guard against null)',
      );
    }
    return text === null
      ? null
      : (text as string).slice(start as number, end as number | undefined);
  },
};
