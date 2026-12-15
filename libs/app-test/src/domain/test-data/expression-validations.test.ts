import { describe, expect, it } from 'vitest';

import type { Facts } from '../expressions/facts.ts';
import { parseExpressionValidations, valueRules } from './expression-validations.ts';
import { generateValue } from './generate.ts';

// The rules dpa/dpa-04-personvernombud has in models/melding.validation.json, and a shared one from `definitions`.
const config = {
  validations: {
    'Innsender.epost2': [
      {
        message: 'E-postadressen må være lik som 1.5 E-post',
        severity: 'error',
        condition: [
          'notEquals',
          ['dataModel', 'Innsender.epost2'],
          ['dataModel', 'Innsender.epost'],
        ],
      },
    ],
    'Virksomhet.orgNr': [
      {
        message: 'Organisasjonsnummeret må være gyldig',
        condition: ['lessThan', ['dataModel', 'Virksomhet.orgNr'], 99999999],
      },
    ],
    'Innsender.kommentar': ['ikkeTest', { ref: 'kortTekst', severity: 'warning' }],
  },
  definitions: {
    ikkeTest: { message: 'Ikke Test', condition: ['equals', ['dataModel', ['argv', 0]], 'Test'] },
    kortTekst: {
      message: 'For lang',
      condition: ['greaterThan', ['stringLength', ['dataModel', ['argv', 0]]], 3],
    },
  },
};

const rules = parseExpressionValidations(config);
const factsWith = (data: object): Facts => ({
  data: { defaultDataType: 'melding', models: { melding: data } },
});

describe('expression validations', () => {
  it('reads the rules, with shared ones from definitions and the field’s own entry taking precedence', () => {
    expect(rules.map(({ field, severity }) => [field, severity])).toEqual([
      ['Innsender.epost2', 'error'],
      ['Virksomhet.orgNr', 'error'],
      ['Innsender.kommentar', 'error'],
      ['Innsender.kommentar', 'warning'],
    ]);
  });

  it('prefers the value of the field a field must equal', () => {
    const facts = factsWith({ Innsender: { epost: 'kari.nordmann@example.com' } });
    const forRepeat = valueRules(rules, 'Innsender.epost2', facts, 'melding')!;
    expect(forRepeat.preferred).toEqual(['kari.nordmann@example.com']);
    expect(forRepeat.fits('ola@example.com')).toBe(false);
    expect(
      generateValue({
        componentType: 'Input',
        component: {},
        field: 'Innsender.epost2',
        label: 'Gjenta e-post',
        attempt: 0,
        rules: forRepeat,
      }),
    ).toEqual({ value: 'kari.nordmann@example.com', source: 'rule' });
  });

  it('skips values that make an error rule true, also one that names the field with argv', () => {
    const facts = factsWith({});
    expect(valueRules(rules, 'Virksomhet.orgNr', facts, 'melding')!.fits(1)).toBe(false);
    expect(valueRules(rules, 'Virksomhet.orgNr', facts, 'melding')!.fits(310000000)).toBe(true);
    const comment = valueRules(rules, 'Innsender.kommentar', facts, 'melding')!;
    expect(
      generateValue({
        componentType: 'Input',
        component: {},
        field: 'Innsender.kommentar',
        attempt: 0,
        rules: comment,
      })?.value,
    ).not.toBe('Test');
  });

  it('has nothing to say about a field without rules', () => {
    expect(valueRules(rules, 'Annet.felt', factsWith({}), 'melding')).toBeUndefined();
  });
});
