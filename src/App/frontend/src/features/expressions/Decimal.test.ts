import { Decimal } from 'src/features/expressions/Decimal';

describe('Decimal', () => {
  describe('add', () => {
    test.each`
      term1  | term2   | sum
      ${1}   | ${2}    | ${3}
      ${1}   | ${-2}   | ${-1}
      ${1}   | ${0.1}  | ${1.1}
      ${1}   | ${-0.1} | ${0.9}
      ${0.1} | ${0.2}  | ${0.3}
    `('$term1 + $term2 = $sum', ({ term1, term2, sum }) => {
      expect(Decimal.add(term1, term2)).toBe(sum);
    });
  });

  describe('subtract', () => {
    test.each`
      minuend | subtrahend | difference
      ${3}    | ${2}       | ${1}
      ${3}    | ${4}       | ${-1}
      ${3}    | ${-2}      | ${5}
      ${3}    | ${0.1}     | ${2.9}
      ${-3}   | ${2}       | ${-5}
      ${0.3}  | ${0.2}     | ${0.1}
    `('$minuend - $subtrahend = $difference', ({ minuend, subtrahend, difference }) => {
      expect(Decimal.subtract(minuend, subtrahend)).toBe(difference);
    });
  });

  describe('multiply', () => {
    test.each`
      factor1 | factor2 | product
      ${3}    | ${2}    | ${6}
      ${3}    | ${-2}   | ${-6}
      ${4}    | ${0.5}  | ${2}
      ${4}    | ${-0.5} | ${-2}
      ${3}    | ${0.1}  | ${0.3}
    `('$factor1 * $factor2 = $product', ({ factor1, factor2, product }) => {
      expect(Decimal.multiply(factor1, factor2)).toBe(product);
    });
  });

  describe('divide', () => {
    test.each`
      dividend | divisor | quotient
      ${6}     | ${3}    | ${2}
      ${6}     | ${-3}   | ${-2}
      ${2}     | ${0.5}  | ${4}
      ${2}     | ${-0.5} | ${-4}
      ${-6}    | ${3}    | ${-2}
      ${0.3}   | ${0.1}  | ${3}
    `('$dividend / $divisor = $quotient', ({ dividend, divisor, quotient }) => {
      expect(Decimal.divide(dividend, divisor)).toBe(quotient);
    });
  });

  describe('sum', () => {
    test.each`
      list                | sum
      ${[]}               | ${0}
      ${[1]}              | ${1}
      ${[1, 2, 3]}        | ${6}
      ${[1, -2]}          | ${-1}
      ${[0.1, 0.2]}       | ${0.3}
      ${[1e20, 1, -1e20]} | ${1}
    `('sum($list) = $sum', ({ list, sum }) => {
      expect(Decimal.sum(list)).toBe(sum);
    });
  });

  describe('average', () => {
    test.each`
      list                | average
      ${[0]}              | ${0}
      ${[1]}              | ${1}
      ${[2, 2, 7, 5]}     | ${4}
      ${[1, -2]}          | ${-0.5}
      ${[0.1, 0.2]}       | ${0.15}
      ${[1e20, 3, -1e20]} | ${1}
    `('average($list) = $average', ({ list, average }) => {
      expect(Decimal.average(list)).toBe(average);
    });
  });

  describe('the range of the decimal type on the backend', () => {
    const max = 7.922816251426433e28;
    const overflow = 'Arithmetic overflow';

    it('calculates with the largest and the smallest number in range', () => {
      expect(Decimal.add(max, 0)).toBe(max);
      expect(Decimal.subtract(-max, 0)).toBe(-max);
      expect(Decimal.sum([max])).toBe(max);
      expect(Decimal.average([max, -max])).toBe(0);
    });

    it.each([
      ['add', () => Decimal.add(7.922816251426434e28, 0)],
      ['subtract', () => Decimal.subtract(0, 1e29)],
      ['multiply', () => Decimal.multiply(1e29, 0)],
      ['divide', () => Decimal.divide(1e29, 1e29)],
      ['sum', () => Decimal.sum([1e29])],
      ['average', () => Decimal.average([1e29])],
      ['add', () => Decimal.add(Infinity, 0)],
    ])('%s fails for a number outside the range', (_, operation) => {
      expect(operation).toThrow(overflow);
    });

    it.each([
      ['add', () => Decimal.add(max, max)],
      ['subtract', () => Decimal.subtract(-max, max)],
      ['multiply', () => Decimal.multiply(1e15, 1e14)],
      ['divide', () => Decimal.divide(1e20, 1e-10)],
      ['sum', () => Decimal.sum([max, max])],
      ['sum, on the way', () => Decimal.sum([max, max, -max])],
      ['average, in the sum', () => Decimal.average([max, max])],
    ])('%s fails for a result outside the range', (_, operation) => {
      expect(operation).toThrow(overflow);
    });
  });
});
