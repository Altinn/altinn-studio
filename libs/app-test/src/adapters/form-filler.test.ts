import { describe, expect, it } from 'vitest';

import { asTypedDate } from './form-filler.ts';

describe('asTypedDate', () => {
  it('types the date in the format of the datepicker, written in either case', () => {
    expect(asTypedDate('2024-03-01')).toBe('01.03.2024');
    expect(asTypedDate('2024-03-01', 'DD.MM.YYYY')).toBe('01.03.2024');
    expect(asTypedDate('2024-03-01', 'MM/dd/yyyy')).toBe('03/01/2024');
  });
});
