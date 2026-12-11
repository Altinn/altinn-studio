import { describe, expect, it } from 'vitest';

import { deepMerge, differences, isSavedAs } from './form-data.ts';

describe('form data', () => {
  it('merges objects key by key and replaces lists', () => {
    expect(
      deepMerge({ Person: { Name: 'Ola', Tags: ['a'] } }, { Person: { Tags: ['b'] } }),
    ).toEqual({ Person: { Name: 'Ola', Tags: ['b'] } });
  });

  it('compares only the fields the expected data names', () => {
    expect(differences({ Person: { Name: 'Ola', Age: 40 } }, { Person: { Name: 'Ola' } })).toEqual(
      [],
    );
    expect(
      differences({ Rows: [{ A: 1 }] }, { Person: { Name: 'Ola' }, Rows: [{ A: 2 }] }),
    ).toEqual(['Person.Name is undefined, expected "Ola"', 'Rows[0].A is 1, expected 2']);
  });

  it('sees checkboxes as saved in any order, and a date by its day', () => {
    expect(isSavedAs('b,a', ['a', 'b'], 'Checkboxes')).toBe(true);
    expect(isSavedAs('2026-01-15T00:00:00Z', '2026-01-15', 'Datepicker')).toBe(true);
    expect(isSavedAs(1, '1', 'Input')).toBe(true);
    expect(isSavedAs('', 'x', 'Input')).toBe(false);
  });
});
