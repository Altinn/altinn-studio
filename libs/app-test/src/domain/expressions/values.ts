export type Value = string | number | boolean | null | Value[] | { [key: string]: Value };

export type Expression = [string, ...unknown[]];

export type ValueType = 'boolean' | 'string' | 'number' | 'any' | 'date' | 'list' | 'object';

/** What the oracle cannot decide from the facts it has. It is never replaced by a guess. */
export class Unknown {
  readonly reason: string;

  constructor(reason: string) {
    this.reason = reason;
  }
}

export type Outcome = Value | Unknown;

export const unknownWithout = (fact: string) => new Unknown(`${fact} is not known`);

/** An expression that app-frontend would also fail on. The app logs it and uses the property's default value. */
export class ExpressionError extends Error {}

export const isUnknown = (outcome: unknown): outcome is Unknown => outcome instanceof Unknown;

export const isExpression = (input: unknown): input is Expression =>
  Array.isArray(input) && input.length > 0 && typeof input[0] === 'string';

export function isValidValue(value: unknown): value is Value {
  return (
    typeof value === 'string' ||
    typeof value === 'number' ||
    typeof value === 'boolean' ||
    value === null ||
    isValidList(value) ||
    isValidObject(value)
  );
}

export const isValidList = (value: unknown): value is Value[] =>
  Array.isArray(value) && value.every(isValidValue);

export function isValidObject(value: unknown): value is { [key: string]: Value } {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) {
    return false;
  }
  const prototype = Object.getPrototypeOf(value);
  const isPlainObject = prototype === Object.prototype || prototype === null;
  return isPlainObject && Object.values(value).every(isValidValue);
}
