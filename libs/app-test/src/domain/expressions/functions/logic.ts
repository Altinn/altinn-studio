import { type CastValue, castTo } from '../casting.ts';
import type { ExpressionDate } from '../dates.ts';
import type { Implementation } from '../evaluate.ts';
import type { compareOperators } from '../validation.ts';
import { ExpressionError, type ValueType } from '../values.ts';

type Operator = (typeof compareOperators)[number];

interface OperatorRule {
  type: ValueType;
  bothRequired: boolean;
  check?: (a: ExpressionDate, b: ExpressionDate) => void;
  test: (a: never, b: never) => boolean;
}

function checkTimeZones(a: ExpressionDate, b: ExpressionDate) {
  const eitherIsLocal = a.timeZone === 'local' || b.timeZone === 'local';
  if (a.timeZone !== b.timeZone && eitherIsLocal) {
    throw new ExpressionError('Can not compare timestamps where only one specify timezone');
  }
}

function checkSameDayTimeZones(a: ExpressionDate, b: ExpressionDate) {
  checkTimeZones(a, b);
  if (a.timeZone !== b.timeZone) {
    throw new ExpressionError(
      'Can not figure out if timestamps in different timezones are in the same day',
    );
  }
}

const numbers = (test: (a: number, b: number) => boolean): OperatorRule => ({
  type: 'number',
  bothRequired: true,
  test,
});
const dates = (test: (a: number, b: number) => boolean): OperatorRule => ({
  type: 'date',
  bothRequired: true,
  check: checkTimeZones,
  test: (a: ExpressionDate, b: ExpressionDate) => test(a.date.getTime(), b.date.getTime()),
});

const operators: Record<Operator, OperatorRule> = {
  equals: { type: 'string', bothRequired: false, test: (a, b) => a === b },
  greaterThan: numbers((a, b) => a > b),
  greaterThanEq: numbers((a, b) => a >= b),
  lessThan: numbers((a, b) => a < b),
  lessThanEq: numbers((a, b) => a <= b),
  isBefore: dates((a, b) => a < b),
  isBeforeEq: dates((a, b) => a <= b),
  isAfter: dates((a, b) => a > b),
  isAfterEq: dates((a, b) => a >= b),
  isSameDay: {
    type: 'date',
    bothRequired: true,
    check: checkSameDayTimeZones,
    test: (a: ExpressionDate, b: ExpressionDate) => a.date.toDateString() === b.date.toDateString(),
  },
};

export function compare(operator: Operator, left: CastValue, right: CastValue): boolean {
  const rule = operators[operator];
  const a = castTo(rule.type, left as never);
  const b = castTo(rule.type, right as never);
  if (rule.bothRequired && (a === null || b === null)) {
    return false;
  }
  rule.check?.(a as ExpressionDate, b as ExpressionDate);
  return rule.test(a as never, b as never);
}

export const logicFunctions: Record<string, Implementation> = {
  equals: (_, a, b) => compare('equals', a, b),
  notEquals: (_, a, b) => !compare('equals', a, b),
  greaterThan: (_, a, b) => compare('greaterThan', a, b),
  greaterThanEq: (_, a, b) => compare('greaterThanEq', a, b),
  lessThan: (_, a, b) => compare('lessThan', a, b),
  lessThanEq: (_, a, b) => compare('lessThanEq', a, b),
  compare: (_, left, operator, right, negatedRight) =>
    operator === 'not'
      ? !compare(right as Operator, left, negatedRight)
      : compare(operator as Operator, left, right),
  not: (_, value) => !value,
  and: (_, ...values) => values.every(Boolean),
  or: (_, ...values) => values.some(Boolean),
  if: (_, condition, result, _else, elseResult) =>
    (condition === true ? result : (elseResult ?? null)) as never,
};
