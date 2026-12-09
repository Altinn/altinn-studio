import { type ExpressionDate, parseDate } from './dates.ts';
import {
  ExpressionError,
  isValidList,
  isValidObject,
  type Value,
  type ValueType,
} from './values.ts';

export type CastValue = Value | ExpressionDate;

interface TypeRule {
  nullable: boolean;
  accepts: ValueType[];
  cast: (value: Value) => CastValue;
}

const scalarTypes: ValueType[] = ['boolean', 'string', 'number', 'any'];

const typeRules: Record<ValueType, TypeRule> = {
  boolean: { nullable: true, accepts: scalarTypes, cast: toBoolean },
  string: { nullable: true, accepts: scalarTypes, cast: toText },
  number: { nullable: true, accepts: scalarTypes, cast: toNumber },
  any: { nullable: true, accepts: [...scalarTypes, 'list', 'object'], cast: (value) => value },
  date: { nullable: true, accepts: ['string', 'date', 'any'], cast: toDate },
  list: { nullable: false, accepts: ['list', 'any'], cast: toList },
  object: { nullable: false, accepts: ['object', 'any'], cast: toObject },
};

export function typeOf(value: unknown): ValueType {
  switch (typeof value) {
    case 'number':
    case 'bigint':
      return 'number';
    case 'string':
      return 'string';
    case 'boolean':
      return 'boolean';
    default:
      return 'any';
  }
}

export function castTo(type: ValueType, value: Value | undefined): CastValue {
  const rule = typeRules[type];
  if (rule.nullable && (value === null || value === undefined || value === 'null')) {
    return null;
  }
  const actualType = typeOf(value);
  if (!rule.accepts.includes(actualType)) {
    throw new ExpressionError(`Expected argument to be ${type}, got ${actualType}`);
  }
  return rule.cast(value as Value);
}

export const isNullable = (type: ValueType) => typeRules[type].nullable;

export const accepts = (type: ValueType, actual: ValueType) =>
  typeRules[type].accepts.includes(actual);

/** Surrounding whitespace is ignored, as the backend does. A thousands separator makes the text not a number. */
export function parseNumber(text: string): number | undefined {
  const trimmed = text.trim();
  if (/^-?\d+$/.test(trimmed)) {
    return parseInt(trimmed, 10);
  }
  if (/^-?\d+\.\d+$/.test(trimmed) || /^[-+]?(\d+(\.\d+)?|\.\d+)([eE][-+]?\d+)$/.test(trimmed)) {
    return parseFloat(trimmed);
  }
  return undefined;
}

function unexpected(expected: string, value: Value): ExpressionError {
  const commaHint =
    expected === 'number' && typeof value === 'string' && value.includes(',')
      ? ' (a comma is not a decimal separator, use a period)'
      : '';
  return new ExpressionError(
    `Expected ${expected}, got value ${JSON.stringify(value)}${commaHint}`,
  );
}

function toBoolean(value: Value): boolean {
  if (typeof value === 'boolean') {
    return value;
  }
  if (value === 'true' || value === 'false') {
    return value === 'true';
  }
  const number =
    typeof value === 'string' ? parseNumber(value) : typeof value === 'number' ? value : undefined;
  if (number === 1 || number === 0) {
    return number === 1;
  }
  throw unexpected('boolean', value);
}

function toText(value: Value): string | null {
  if (typeof value === 'number' || typeof value === 'boolean') {
    return JSON.stringify(value);
  }
  // Case-insensitive, so that comparisons of these words are too.
  const lowerCase = typeof value === 'string' ? value.toLowerCase() : undefined;
  if (lowerCase === 'null') {
    return null;
  }
  if (lowerCase === 'true' || lowerCase === 'false') {
    return lowerCase;
  }
  return `${value}`;
}

function toNumber(value: Value): number {
  if (typeof value === 'number') {
    return value;
  }
  const number = typeof value === 'string' ? parseNumber(value) : undefined;
  if (number === undefined) {
    throw unexpected('number', value);
  }
  return number;
}

function toDate(value: Value): ExpressionDate | null {
  if (typeof value === 'number') {
    return parseDate(String(value));
  }
  if (typeof value === 'string') {
    return value ? parseDate(value) : null;
  }
  throw unexpected('date', value);
}

function toList(value: Value): Value[] {
  if (!isValidList(value)) {
    throw unexpected('list', value);
  }
  return value;
}

function toObject(value: Value): { [key: string]: Value } {
  if (!isValidObject(value)) {
    throw unexpected('object', value);
  }
  return value;
}
