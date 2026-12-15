import { describe, expect, it } from 'vitest';

import { generateValue, type ValueRequest } from './generate.ts';
import {
  accountNumber,
  legalEntityIdentifier,
  nationalIdentityNumber,
  organisationNumber,
} from './norwegian-numbers.ts';
import { type SchemaNode, schemaAt } from './schema.ts';

// The shape of a data model schema from Altinn Studio, with patterns found in production apps.
const schema: SchemaNode & { $defs: Record<string, SchemaNode> } = {
  type: 'object',
  properties: {
    Melder: { $ref: '#/$defs/Kontaktperson' },
    Antall: { type: 'integer', minimum: 0, maximum: 3 },
    Barn: { type: 'array', items: { $ref: '#/$defs/Barn' } },
    Kommentar: { oneOf: [{ type: 'null' }, { type: 'string', maxLength: 4 }] },
  },
  $defs: {
    Kontaktperson: {
      type: 'object',
      properties: {
        Navn: { type: 'string', maxLength: 128 },
        Telefonnummer: { type: 'string', maxLength: 48, pattern: '^((00)?|(\\+)?|()?)\\d{8,}$' },
        Epost: { type: 'string', pattern: '^\\S+@\\S+\\.[A-Za-z]{2,}$' },
        Organisasjonsnummer: { type: 'string', pattern: '^[0-9]{9}$' },
      },
    },
    Barn: {
      type: 'object',
      properties: { Fodselsnummer: { type: 'string', pattern: '^\\d{11}$' } },
    },
  },
};

const request = (field: string, overrides: Partial<ValueRequest> = {}): ValueRequest => ({
  componentType: 'Input',
  component: {},
  field,
  schema: schemaAt(schema, field),
  attempt: 0,
  ...overrides,
});

describe('test data', () => {
  it('follows $ref, oneOf and array items to the schema of a field', () => {
    expect(schemaAt(schema, 'Melder.Telefonnummer')?.maxLength).toBe(48);
    expect(schemaAt(schema, 'Barn[0].Fodselsnummer')?.pattern).toBe('^\\d{11}$');
    expect(schemaAt(schema, 'Kommentar')?.maxLength).toBe(4);
    expect(schemaAt(schema, 'Finnes.Ikke')).toBeUndefined();
  });

  it('makes Norwegian numbers with valid control digits', () => {
    expect(organisationNumber()).toMatch(/^\d{9}$/);
    expect(nationalIdentityNumber()).toMatch(/^010190\d{5}$/);
    expect(accountNumber()).toMatch(/^1503\d{7}$/);
  });

  it('makes text that fits what the field is about, its pattern and its length', () => {
    expect(generateValue(request('Melder.Navn'))).toEqual({
      value: 'Kari Nordmann',
      source: 'kind',
      kind: 'name',
    });
    expect(generateValue(request('Melder.Telefonnummer'))?.value).toBe('99999999');
    expect(generateValue(request('Melder.Epost'))?.value).toBe('kari.nordmann@example.com');
    expect(generateValue(request('Melder.Organisasjonsnummer'))?.value).toBe('991825827');
    expect(generateValue(request('Barn[0].Fodselsnummer'))?.value).toBe(nationalIdentityNumber());
    expect(String(generateValue(request('Kommentar'))?.value).length).toBeLessThanOrEqual(4);
  });

  it('takes a number within the limits, and the next value on the next attempt', () => {
    expect(generateValue(request('Antall'))).toEqual({ value: 1, source: 'number' });
    expect(generateValue(request('Antall', { attempt: 5 }))?.value).toBe(3);
    expect(generateValue(request('Melder.Telefonnummer', { attempt: 1 }))?.value).toBe(
      '+4799999999',
    );
  });

  it('chooses one of the options, and cannot choose when the options are not known', () => {
    const options = [{ value: '' }, { value: 'gift' }, { value: 'ugift' }];
    expect(generateValue(request('X', { componentType: 'RadioButtons', options }))?.value).toBe(
      'gift',
    );
    expect(
      generateValue(request('X', { componentType: 'Checkboxes', options, attempt: 1 }))?.value,
    ).toEqual(['ugift']);
    expect(generateValue(request('X', { componentType: 'Dropdown', options: [] }))).toBeUndefined();
    expect(
      generateValue(
        request('Egenerklaering', {
          componentType: 'Checkboxes',
          options: [{ value: 'riktig' }, { value: 'kjent' }],
        }),
      )?.value,
    ).toEqual(['riktig', 'kjent']);
  });

  it('makes a period the last two weeks of last year, and other dates today', () => {
    const date = (field: string, component: Record<string, unknown> = {}, attempt = 0) =>
      generateValue(
        request(field, { componentType: 'Datepicker', component, attempt, today: '2026-12-11' }),
      )?.value;
    expect(date('Dato')).toBe('2026-12-11');
    expect(date('Dato', {}, 1)).toBe('2026-11-11');
    expect(date('Fastsettelse.Dato', { maxDate: 'today' })).toBe('2026-12-11');
    expect(date('FraDato')).toBe('2025-12-17');
    expect(date('TilDato')).toBe('2025-12-31');
    expect(date('Regnskapsperiode.Regnskapsslutt', { maxDate: 'today' })).toBe('2025-12-31');
    expect(date('Regnskapsperiode.Regnskapsstart', { maxDate: 'today' })).toBe('2025-12-17');
    expect(date('Periode.Til', {}, 1)).toBe('2026-12-11');
  });

  it('starts the period tomorrow when the datepicker allows no earlier date', () => {
    const date = (field: string, component: Record<string, unknown>) =>
      generateValue(
        request(field, { componentType: 'Datepicker', component, attempt: 0, today: '2026-12-11' }),
      )?.value;
    expect(date('FraDato', { minDate: 'today' })).toBe('2026-12-12');
    expect(date('TilDato', { minDate: 'today' })).toBe('2026-12-26');
    expect(date('Dato', { minDate: 'tomorrow' })).toBe('2027-01-10');
    expect(date('Dato', { minDate: '2027-06-01' })).toBe('2027-06-01');
  });

  it('puts an earlier occasion before the period', () => {
    const date = (field: string, label?: string) =>
      generateValue(
        request(field, {
          componentType: 'Datepicker',
          component: {},
          label,
          attempt: 0,
          today: '2026-12-11',
        }),
      )?.value;
    expect(date('supervisionPreviousDate', 'Dato for førre tilsyn')).toBe('2025-06-01');
    expect(date('Tjeneste.Sluttdato')).toBe('2025-12-31');
  });

  it('does not take words that only begin with til or fra for a period', () => {
    const date = (field: string) =>
      generateValue(
        request(field, {
          componentType: 'Datepicker',
          component: {},
          attempt: 0,
          today: '2026-12-11',
        }),
      )?.value;
    expect(date('Tilsynsdato')).toBe('2026-12-11');
    expect(date('FravaerDato')).toBe('2026-12-11');
  });

  it('gives a year field the year of the period', () => {
    expect(
      generateValue(request('Regnskapsperiode.Regnskapsaar', { today: '2026-12-11' }))?.value,
    ).toBe('2025');
    expect(generateValue(request('Tilsyn.Dato', { today: '2026-12-11' }))?.value).toBe(
      '11.12.2026',
    );
  });

  it('takes an organisation number that exists in the register the app looks it up in', () => {
    const number = (businessRegister?: 'production' | 'test', attempt = 0) =>
      generateValue(request('Melder.Organisasjonsnummer', { businessRegister, attempt }))?.value;
    expect(number('production')).toBe('991825827');
    expect(number('test')).toBe('310857734');
    expect(number(undefined, 1)).toBe('310857734');
    expect(number('test', 1)).toBe('991825827');
    expect(
      generateValue(request('X', { schema: { type: 'string', pattern: '^[0-9]{9}$' } }))?.value,
    ).toBe('991825827');
  });

  it('gives a birth date the day of the synthetic national identity number', () => {
    expect(
      generateValue(request('Person.Fodselsdato', { componentType: 'Datepicker' }))?.value,
    ).toBe('1990-01-01');
  });

  it('makes a Legal Entity Identifier with valid check digits', () => {
    const lei = legalEntityIdentifier();
    expect(lei).toMatch(/^[0-9A-Z]{18}\d{2}$/);
    const numeric = [...lei].map((char) => parseInt(char, 36)).join('');
    expect(BigInt(numeric) % 97n).toBe(1n);
    expect(generateValue(request('Foretak.LEI'))?.value).toBe(lei);
    expect(generateValue(request('Foretak.Lei-kode'))?.value).toBe(lei);
  });
});
