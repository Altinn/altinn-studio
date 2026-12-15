import type { BusinessRegister } from '../app-map/app-files.ts';
import type { FieldValue } from '../form-data.ts';
import { lastYear, shifted, todayIso } from './days.ts';
import type { ValueRules } from './expression-validations.ts';
import { dateRoleOf, isDeclaration, kindsOf } from './kinds.ts';
import { accountNumber, nationalIdentityNumber } from './norwegian-numbers.ts';
import { patternExample } from './pattern-example.ts';
import { organisationNumbers } from './registers.ts';
import { type SchemaNode, typeOf } from './schema.ts';

/** What a value is made for: one field, filled in with one component. */
export interface ValueRequest {
  componentType: string;
  /** The component's own limits, such as `maxLength`, `minDate`, `maxDate` and `formatting`. */
  component: Record<string, unknown>;
  field: string;
  /** The app's text for the field, which says what it is about when its name does not. */
  label?: string;
  schema?: SchemaNode;
  /** The options the component offers, for RadioButtons, Checkboxes and Dropdown. */
  options?: { value: unknown }[];
  /** 0 for the first value, then higher for the next one to try when the app refuses the first. */
  attempt: number;
  /** The day dates are made from, as `YYYY-MM-DD`. Today when left out. */
  today?: string;
  /** What the data type's `validation.json` says about the field, so the value does not break its rules. */
  rules?: ValueRules;
  /** The Business Register the app looks organisation numbers up in, so the number is one it finds. */
  businessRegister?: BusinessRegister;
  /** The dates already in the form, as `YYYY-MM-DD`, which a date without a role is tried near. */
  datesInForm?: string[];
}

/** Where a value came from, so a report can say why the test filled in what it did. */
export type ValueSource =
  'option' | 'enum' | 'number' | 'date' | 'boolean' | 'kind' | 'pattern' | 'text' | 'rule';

export interface GeneratedValue {
  value: FieldValue;
  source: ValueSource;
  /** What the field was taken to be, such as `email`, when `source` is `kind`. */
  kind?: string;
}

interface Candidate {
  value: string;
  source: ValueSource;
  kind?: string;
}

const generic = [
  'Test',
  'Testverdi',
  'Kari Nordmann',
  '12345678',
  '99999999',
  '1',
  'A',
  '0150',
  'kari.nordmann@example.com',
];

/** Digits of the length a pattern such as `^[0-9]{9}$` or `^\d{2,4}$` asks for. */
function digitsFromPattern(
  pattern: string | undefined,
  businessRegister?: BusinessRegister,
): string[] {
  const counted = pattern?.match(/^\^?(?:\\d|\[0-9\])\{(\d+)(?:,(\d*))?\}\$?$/);
  if (!counted) {
    return [];
  }
  const length = Number(counted[1]);
  if (length === 9) return [...organisationNumbers(businessRegister), '1'.repeat(9)];
  if (length === 11) return [nationalIdentityNumber(), accountNumber(), '1'.repeat(11)];
  return ['1'.repeat(length)];
}

function fitsPattern(value: string, pattern: string | undefined): boolean {
  if (!pattern) {
    return true;
  }
  try {
    return new RegExp(pattern, 'u').test(value);
  } catch {
    try {
      return new RegExp(pattern).test(value);
    } catch {
      return true;
    }
  }
}

function textValue(request: ValueRequest): GeneratedValue | undefined {
  const { schema, component, label, field, attempt } = request;
  const today = request.today ?? todayIso();
  const words = `${field} ${label ?? ''}`;
  const maxLength = Math.min(
    schema?.maxLength ?? Infinity,
    Number(component.maxLength ?? Infinity),
  );
  const minLength = schema?.minLength ?? 0;
  const numeric =
    component.formatting !== undefined && JSON.stringify(component.formatting).includes('number');
  const candidates: Candidate[] = [
    ...kindsOf(words, schema?.format).flatMap(({ kind, values }) =>
      values({ today, businessRegister: request.businessRegister }).map((value) => ({
        value,
        source: 'kind' as const,
        kind,
      })),
    ),
    ...digitsFromPattern(schema?.pattern, request.businessRegister).map((value) => ({
      value,
      source: 'pattern' as const,
    })),
    ...[patternExample(schema?.pattern)]
      .filter((value): value is string => value !== undefined)
      .map((value) => ({ value, source: 'pattern' as const })),
    ...(numeric ? ['12345', '1'] : [...generic, lastYear(today)]).map((value) => ({
      value,
      source: 'text' as const,
    })),
  ];
  const fitting = candidates.filter(
    ({ value }) =>
      value.length >= minLength && value.length <= maxLength && fitsPattern(value, schema?.pattern),
  );
  if (fitting.length === 0) {
    return undefined;
  }
  const { value, source, kind } = fitting[attempt % fitting.length];
  return { value, source, ...(kind ? { kind } : {}) };
}

function numberValue(schema: SchemaNode, attempt: number): GeneratedValue {
  const integer = typeOf(schema) === 'integer';
  const low =
    schema.minimum ??
    (schema.exclusiveMinimum === undefined ? 1 : schema.exclusiveMinimum + (integer ? 1 : 0.5));
  const high =
    schema.maximum ??
    (schema.exclusiveMaximum === undefined
      ? Infinity
      : schema.exclusiveMaximum - (integer ? 1 : 0.5));
  const value = Math.min(Math.max(low, 1) + attempt, high);
  return { value: integer ? Math.round(value) : value, source: 'number' };
}

/**
 * The bound a datepicker's `minDate` or `maxDate` sets, as `YYYY-MM-DD`: a flag such as `today`, or a date, which an
 * expression on another field has been evaluated to before the value is made.
 */
function dateBound(bound: unknown, today: string): string | undefined {
  const flags: Record<string, number> = {
    today: 0,
    yesterday: -1,
    tomorrow: 1,
    oneYearAgo: -365,
    oneYearFromNow: 365,
  };
  if (typeof bound !== 'string') {
    return undefined;
  }
  if (bound in flags) {
    return shifted(today, flags[bound]);
  }
  return /^\d{4}-\d{2}-\d{2}/.test(bound) ? bound.slice(0, 10) : undefined;
}

/**
 * Dates as apps check them. A period is the last two weeks of last year, 17 to 31 December: short enough for a limit
 * of three weeks or three months, in the year a year field gets, ending on 31 December and before the dates that
 * follow it. When the datepicker allows no date before today, the period starts tomorrow, since an app that compares
 * with the time now counts today as past, and lasts two weeks. An earlier occasion comes before the period. Other
 * dates are today, since apps check them against today, such as not in the future or not more than ten years back,
 * and then two weeks after each date already in the form. A birth
 * date is the one in the synthetic national identity number, so age checks pass. Dates outside the datepicker's
 * `minDate` and `maxDate` are left out.
 */
function dateValue(request: ValueRequest): GeneratedValue {
  const { component, field, label, attempt } = request;
  const today = request.today ?? todayIso();
  const words = `${field} ${label ?? ''}`;
  const min = dateBound(component.minDate, today);
  const max = dateBound(component.maxDate, today);
  const ahead = min !== undefined && min >= today;
  const year = lastYear(today);
  const role = dateRoleOf(words);
  const dates =
    role === 'birth'
      ? ['1990-01-01']
      : role === 'earlier'
        ? [`${year}-06-01`, shifted(today, -30)]
        : role === 'end'
          ? [ahead ? shifted(today, 15) : `${year}-12-31`, today]
          : role === 'start'
            ? [ahead ? shifted(today, 1) : `${year}-12-17`, today]
            : [
                today,
                // The dates in one form are usually about the same time, such as a period and the day it ends.
                ...(request.datesInForm ?? []).map((date) => shifted(date, 14)),
                shifted(today, -30),
                shifted(today, 30),
              ];
  const inside = [...new Set(dates)].filter(
    (date) => (!min || date >= min) && (!max || date <= max),
  );
  const choices = inside.length > 0 ? inside : [min ?? max ?? today];
  return { value: choices[attempt % choices.length], source: 'date' };
}

const isFilledIn = (value: unknown) =>
  value !== null && value !== undefined && String(value) !== '';

// How many of the next values to try for one that passes the field's rules in validation.json.
const RULE_TRIES = 10;

/**
 * A value a user could fill in for the field with the component. What the app declares decides first, and guesses
 * come last:
 * 1. the value the rules in the data type's `validation.json` ask for, such as that of a field it must equal;
 * 2. one of the component's options, or of the schema's enum;
 * 3. one that fits the schema's type, limits, format and pattern, and the datepicker's `minDate` and `maxDate`;
 * 4. one that fits what the field is about by the words in its name and label (`kinds.ts`), and generic text last.
 * Values that break the rules in `validation.json` are skipped. `attempt` takes the next value, for when the app
 * refuses one. Undefined when no value can be made, such as for a dropdown whose options are not known.
 */
export function generateValue(request: ValueRequest): GeneratedValue | undefined {
  const { rules, attempt } = request;
  if (!rules) {
    return valueFor(request);
  }
  const preferred = rules.preferred.filter((value) => rules.fits(value));
  if (preferred.length > 0) {
    return { value: preferred[attempt % preferred.length], source: 'rule' };
  }
  for (let offset = 0; offset < RULE_TRIES; offset += 1) {
    const generated = valueFor({ ...request, attempt: attempt + offset });
    if (!generated || rules.fits(generated.value)) {
      return generated;
    }
  }
  return valueFor(request);
}

function valueFor(request: ValueRequest): GeneratedValue | undefined {
  const { componentType, schema, options, attempt } = request;
  if (
    componentType === 'RadioButtons' ||
    componentType === 'Dropdown' ||
    componentType === 'Checkboxes'
  ) {
    const values = (options ?? [])
      .map((option) => option.value)
      .filter(isFilledIn)
      .map(String);
    if (values.length === 0) {
      return undefined;
    }
    const value = values[attempt % values.length];
    if (componentType !== 'Checkboxes') {
      return { value, source: 'option' };
    }
    // A declaration asks the user to tick every point in it, so all of them are ticked there.
    const declaration = isDeclaration(`${request.field} ${request.label ?? ''}`);
    return { value: declaration ? values : [value], source: 'option' };
  }
  if (componentType === 'Datepicker') {
    return dateValue(request);
  }
  const enumValues = (schema?.enum ?? []).filter(isFilledIn);
  if (enumValues.length > 0) {
    return { value: String(enumValues[attempt % enumValues.length]), source: 'enum' };
  }
  const type = schema ? typeOf(schema) : undefined;
  if (schema && (type === 'integer' || type === 'number')) {
    return numberValue(schema, attempt);
  }
  if (type === 'boolean') {
    return { value: 'true', source: 'boolean' };
  }
  if (schema?.format === 'date' || schema?.format === 'date-time') {
    return dateValue(request);
  }
  return textValue(request);
}
