import { Decimal } from 'decimal.js';

import { castTo } from '../casting.ts';
import type { Implementation } from '../evaluate.ts';
import { ExpressionError, type Value } from '../values.ts';

type Numeric = number | null;

// Decimal arithmetic, so that 0.1 + 0.2 is 0.3 as on the backend.
const add = (a: Numeric, b: Numeric) => Decimal.add(a ?? 0, b ?? 0).toNumber();
const multiply = (a: Numeric, b: Numeric) => Decimal.mul(a ?? 0, b ?? 0).toNumber();

function divide(dividend: Numeric, divisor: Numeric): number {
  if (!divisor) {
    throw new ExpressionError('The second argument is 0, cannot divide by 0');
  }
  return Decimal.div(dividend ?? 0, divisor).toNumber();
}

const toNumbers = (list: Value[] | null): number[] =>
  (list ?? []).map((item) => (castTo('number', item) as Numeric) ?? 0);

export const mathFunctions: Record<string, Implementation> = {
  plus: (_, ...terms) => (terms as Numeric[]).reduce<number>((sum, term) => add(sum, term), 0),
  minus: (_, minuend, subtrahend) =>
    Decimal.sub((minuend as Numeric) ?? 0, (subtrahend as Numeric) ?? 0).toNumber(),
  multiply: (_, ...factors) =>
    (factors as Numeric[]).reduce<number>((product, factor) => multiply(product, factor), 1),
  divide: (_, dividend, divisor) => divide(dividend as Numeric, divisor as Numeric),
  round: (_, number, decimals) =>
    parseFloat(`${(number as Numeric) ?? 0}`).toFixed((decimals as Numeric) ?? 0),
  sum: (_, list) => Decimal.sum(0, ...toNumbers(list as Value[])).toNumber(),
  average: (_, list, emptyFallback) => {
    const numbers = toNumbers(list as Value[]);
    return numbers.length === 0
      ? (emptyFallback as Numeric)
      : Decimal.sum(...numbers)
          .div(numbers.length)
          .toNumber();
  },
  count: (_, list) => (list as Value[] | null)?.length ?? 0,
};
