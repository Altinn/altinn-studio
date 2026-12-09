import { accepts, isNullable } from './casting.ts';
import { argumentType, functionDefinitions, isFunctionName } from './definitions.ts';
import type { ValueType } from './values.ts';

export const compareOperators = [
  'equals',
  'greaterThan',
  'greaterThanEq',
  'lessThan',
  'lessThanEq',
  'isBefore',
  'isBeforeEq',
  'isAfter',
  'isAfterEq',
  'isSameDay',
] as const;

type ArgumentTypes = (ValueType | undefined)[];
type ExtraRule = (rawArgs: unknown[]) => string[];

const isStringOrNull = (value: unknown) => value === null || typeof value === 'string';

const extraRules: Record<string, ExtraRule> = {
  dataModel: (rawArgs) =>
    rawArgs.length > 1 && !isStringOrNull(rawArgs[1])
      ? ['The data type must be a string (expressions cannot be used here)']
      : [],
  component: (rawArgs) =>
    rawArgs.length > 1 && !isStringOrNull(rawArgs[1])
      ? ['The second argument must be a component id (expressions cannot be used here)']
      : [],
  optionLabel: (rawArgs) =>
    typeof rawArgs[0] === 'string'
      ? []
      : ['The first argument must be a string (expressions cannot be used here)'],
  object: (rawArgs) =>
    rawArgs.length % 2 === 1 ? ['The object function must have an even number of arguments'] : [],
  compare: validateCompare,
};
extraRules.displayValue = extraRules.component;

/** The errors app-frontend reports for an expression before it evaluates it. Empty when the expression is valid. */
export function validateExpression(input: unknown): string[] {
  const errors: string[] = [];
  typeOfExpression(input, errors);
  return errors;
}

function typeOfExpression(input: unknown, errors: string[]): ValueType | undefined {
  switch (typeof input) {
    case 'boolean':
      return 'boolean';
    case 'string':
      return 'string';
    case 'number':
    case 'bigint':
      return 'number';
    case 'undefined':
      return undefined;
  }
  if (input === null) {
    return undefined;
  }
  if (!Array.isArray(input)) {
    errors.push(`Invalid type "${typeof input}"`);
    return undefined;
  }
  return typeOfCall(input, errors);
}

function typeOfCall([name, ...rawArgs]: unknown[], errors: string[]): ValueType | undefined {
  if (name === undefined) {
    errors.push('Missing function name in expression');
    return undefined;
  }
  if (typeof name !== 'string') {
    errors.push('Function name in expression should be string');
    return undefined;
  }
  const argumentTypes = rawArgs.map((arg) => typeOfExpression(arg, errors));
  if (!isFunctionName(name)) {
    errors.push(`Function "${name}" not implemented`);
    return undefined;
  }
  errors.push(
    ...argumentTypeErrors(name, argumentTypes),
    ...callErrors(name, rawArgs, argumentTypes),
  );
  return functionDefinitions[name].returns;
}

function argumentTypeErrors(name: string, actual: ArgumentTypes): string[] {
  const count = Math.max(functionDefinitions[name].args.length, actual.length);
  return Array.from({ length: count }, (_, index) => argumentTypeError(name, index, actual)).filter(
    (error): error is string => error !== undefined,
  );
}

function argumentTypeError(name: string, index: number, actual: ArgumentTypes): string | undefined {
  const expected = argumentType(name, index);
  if (expected === undefined) {
    return 'Unexpected argument';
  }
  const actualType = actual[index];
  if (actualType === undefined) {
    const omittedOptional =
      index >= actual.length && functionDefinitions[name].args[index]?.variant === 'optional';
    return isNullable(expected) || omittedOptional
      ? undefined
      : `Expected argument to be ${expected}, got null`;
  }
  return accepts(expected, actualType)
    ? undefined
    : `Expected argument to be ${expected}, got ${actualType}`;
}

function callErrors(name: string, rawArgs: unknown[], actual: ArgumentTypes): string[] {
  const countErrors = name === 'if' ? ifErrors(rawArgs) : argumentCountErrors(name, actual.length);
  return countErrors.length > 0 ? countErrors : (extraRules[name]?.(rawArgs) ?? []);
}

function argumentCountErrors(name: string, actual: number): string[] {
  const { args } = functionDefinitions[name];
  if (args.length === 0) {
    return actual === 0 ? [] : [`Expected 0 argument(s), got ${actual}`];
  }
  const firstOptional = args.findIndex((arg) => arg.variant !== 'required');
  const min = firstOptional === -1 ? args.length : firstOptional;
  const spreads = args.at(-1)?.variant === 'rest';
  if (actual >= min && (spreads || actual <= args.length)) {
    return [];
  }
  const range = spreads ? `${min}+` : min === args.length ? `${min}` : `${min}-${args.length}`;
  return [`Expected ${range} argument(s), got ${actual}`];
}

function ifErrors(rawArgs: unknown[]): string[] {
  if (rawArgs.length === 2) {
    return [];
  }
  const errors =
    rawArgs.length > 2 && rawArgs[2] !== 'else' ? ['Expected third argument to be "else"'] : [];
  return rawArgs.length === 4
    ? errors
    : [...errors, `Expected either 2 arguments (if) or 4 (if + else), got ${rawArgs.length}`];
}

function validateCompare(rawArgs: unknown[]): string[] {
  if (rawArgs.length === 4 && rawArgs[1] !== 'not') {
    return ['Second argument must be "not" when providing 4 arguments in total'];
  }
  const operator = rawArgs[rawArgs.length === 4 ? 2 : 1];
  if (typeof operator !== 'string') {
    return ['Invalid operator (it cannot be an expression or null)'];
  }
  if (!(compareOperators as readonly string[]).includes(operator)) {
    const valid = compareOperators.map((name) => `"${name}"`).join(', ');
    return [`Invalid operator "${operator}", valid operators are ${valid}`];
  }
  return [];
}
