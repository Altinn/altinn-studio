import { describe, expect, it } from 'vitest';

import type { Facts } from '../expressions/facts.ts';
import { datesIn, withDeclaredLimits } from './declared-limits.ts';
import { generateValue } from './generate.ts';

const facts: Facts = {
  data: { defaultDataType: 'model', models: { model: { Periode: { Fra: '2026-12-20' } } } },
};

describe('declared limits', () => {
  it('evaluates a datepicker limit set by an expression, so the date lands inside it', () => {
    const component = withDeclaredLimits(
      { minDate: ['dataModel', 'Periode.Fra'], maxDate: 'today' },
      facts,
    );
    expect(component).toEqual({ minDate: '2026-12-20', maxDate: 'today' });
    expect(
      generateValue({
        componentType: 'Datepicker',
        component: withDeclaredLimits({ minDate: ['dataModel', 'Periode.Fra'] }, facts),
        field: 'Periode.Til',
        attempt: 0,
        today: '2026-12-11',
      })?.value,
    ).toBe('2026-12-26');
  });

  it('leaves out a limit the oracle cannot decide', () => {
    expect(withDeclaredLimits({ minDate: ['externalApi', 'x', 'y'] }, facts)).toEqual({});
  });

  it('tries a date without a role near the dates already in the form', () => {
    const datesInForm = datesIn({ Periode: { Fra: '2025-12-17T00:00:00' }, Navn: 'Kari' });
    expect(datesInForm).toEqual(['2025-12-17']);
    const date = (attempt: number) =>
      generateValue({
        componentType: 'Datepicker',
        component: {},
        field: 'Tjeneste.Dimisjonsdato',
        attempt,
        today: '2026-12-11',
        datesInForm,
      })?.value;
    expect(date(0)).toBe('2026-12-11');
    expect(date(1)).toBe('2025-12-31');
  });
});
