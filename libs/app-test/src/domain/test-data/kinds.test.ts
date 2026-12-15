import { describe, expect, it } from 'vitest';

import { dateRoleOf, isDeclaration, kindsOf } from './kinds.ts';
import { businessRegisterIn, organisationNumbers } from './registers.ts';

describe('the guesses about what a field is', () => {
  it('takes the kind from words in the name or label, or from the schema format', () => {
    expect(kindsOf('Innsender.Epost').map(({ kind }) => kind)).toEqual(['email']);
    expect(kindsOf('Felt', 'uri').map(({ kind }) => kind)).toEqual(['web address']);
    expect(kindsOf('Regnskapsår').map(({ kind }) => kind)).toEqual(['year']);
  });

  it('gives a date its role, and does not take words that only begin with til or fra for a period', () => {
    expect(dateRoleOf('Person.Fodselsdato')).toBe('birth');
    expect(dateRoleOf('Dato for førre tilsyn')).toBe('earlier');
    expect(dateRoleOf('Periode.FraDato')).toBe('start');
    expect(dateRoleOf('Periode.Til')).toBe('end');
    expect(dateRoleOf('Fra og til')).toBe('start');
    expect(dateRoleOf('Tilsynsdato')).toBeUndefined();
    expect(dateRoleOf('FravaerDato')).toBeUndefined();
  });

  it('recognises a declaration', () => {
    expect(isDeclaration('Egenerklaering')).toBe(true);
    expect(isDeclaration('Utgiftstyper')).toBe(false);
  });
});

describe('the business registers', () => {
  it('tells the register an app calls from the first source that names one', () => {
    expect(
      businessRegisterIn([undefined, '"https://data.ppe.brreg.no/enhetsregisteret/api/"']),
    ).toBe('test');
    expect(businessRegisterIn(['"https://data.brreg.no/x"', 'data.ppe.brreg.no'])).toBe(
      'production',
    );
    expect(businessRegisterIn(['', undefined])).toBeUndefined();
  });

  it('offers the organisation in the register the app calls first', () => {
    expect(organisationNumbers('test').slice(0, 2)).toEqual(['310857734', '991825827']);
    expect(organisationNumbers().slice(0, 2)).toEqual(['991825827', '310857734']);
  });
});
