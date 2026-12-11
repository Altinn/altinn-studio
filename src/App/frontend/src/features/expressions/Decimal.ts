import { Decimal as Decimaljs } from 'decimal.js';

interface DecimalFacade {
  add(term1: number, term2: number): number;
  subtract(minuend: number, subtrahend: number): number;
  multiply(factor1: number, factor2: number): number;
  divide(dividend: number, divisor: number): number;
  sum(numbers: number[]): number;
  average(numbers: [number, ...number[]]): number;
}

/** A number or a result outside the range of the decimal type the backend calculates with */
export class ArithmeticOverflowError extends Error {
  constructor() {
    super('Arithmetic overflow: One of the operands or the result of the operation exceeds the supported range');
  }
}

/** The largest value of the decimal type in .NET, 2^96 - 1. The smallest is the same number, negative. */
const MAX_VALUE = new Decimaljs('79228162514264337593543950335');

function inRange(value: Decimaljs): Decimaljs {
  if (value.abs().greaterThan(MAX_VALUE)) {
    throw new ArithmeticOverflowError();
  }
  return value;
}

/** Reads the number from its shortest text, as the backend does, so both find the same numbers in range */
function operand(value: number): Decimaljs {
  return inRange(new Decimaljs(value));
}

/**
 * Keeps every digit of a sum. A number in range has at most 29 digits before the decimal point and 324 after, so
 * no sum of them needs more than this.
 */
const Exact = Decimaljs.clone({ precision: 400 });

/**
 * Adds one number at a time, as the backend does, so that a sum that leaves the range on the way fails on both.
 * The partial sums keep every digit, so terms that cancel later do not take smaller terms with them, and only the
 * total is rounded.
 */
function total(numbers: number[]): Decimaljs {
  const exact = numbers.reduce((sum, number) => inRange(sum.add(operand(number))), new Exact(0));
  return new Decimaljs(exact).toSignificantDigits(Decimaljs.precision);
}

export const Decimal: DecimalFacade = class {
  static add(term1: number, term2: number): number {
    return inRange(operand(term1).add(operand(term2))).toNumber();
  }

  static subtract(minuend: number, subtrahend: number): number {
    return inRange(operand(minuend).sub(operand(subtrahend))).toNumber();
  }

  static multiply(factor1: number, factor2: number): number {
    return inRange(operand(factor1).mul(operand(factor2))).toNumber();
  }

  static divide(dividend: number, divisor: number): number {
    return inRange(operand(dividend).div(operand(divisor))).toNumber();
  }

  static sum(numbers: number[]): number {
    return total(numbers).toNumber();
  }

  static average(numbers: [number, ...number[]]): number {
    return inRange(total(numbers).div(numbers.length)).toNumber();
  }
};
