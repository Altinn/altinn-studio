import { evaluate } from '../expressions/evaluate.ts';
import type { Facts } from '../expressions/facts.ts';
import { isUnknown } from '../expressions/values.ts';
import { type FieldValue, withField } from '../form-data.ts';
import { readField } from '../layout/data-reference.ts';

/**
 * One rule from a data type's `validation.json`: app-frontend shows `message` on `field` when `condition` is true.
 * The backend runs the same rules, so a value that makes an error rule true stops the user.
 */
export interface ExpressionValidation {
  field: string;
  condition: unknown;
  message: string;
  severity: string;
}

interface RawRule {
  ref?: string;
  message?: string;
  severity?: string;
  condition?: unknown;
}

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * The rules in a `validation.json`, with the shared ones in `definitions` filled in where a field refers to them by
 * name or with `ref`, and what the field's own entry says taking precedence.
 */
export function parseExpressionValidations(config: unknown): ExpressionValidation[] {
  if (!isRecord(config) || !isRecord(config.validations)) {
    return [];
  }
  const definitions = isRecord(config.definitions) ? config.definitions : {};
  const resolve = (entry: unknown): RawRule | undefined => {
    if (typeof entry === 'string') {
      return isRecord(definitions[entry]) ? (definitions[entry] as RawRule) : undefined;
    }
    if (!isRecord(entry)) {
      return undefined;
    }
    const rule = entry as RawRule;
    const shared = rule.ref && isRecord(definitions[rule.ref]) ? definitions[rule.ref] : {};
    return { ...(shared as RawRule), ...rule };
  };
  return Object.entries(config.validations).flatMap(([field, entries]) =>
    (Array.isArray(entries) ? entries : []).flatMap((entry) => {
      const rule = resolve(entry);
      return rule?.condition === undefined
        ? []
        : [
            {
              field,
              condition: rule.condition,
              message: rule.message ?? '',
              severity: rule.severity ?? 'error',
            },
          ];
    }),
  );
}

/** What the rules say about the values of one field: the ones they point to, and whether a value passes them. */
export interface ValueRules {
  /** Values the rules ask for, such as the value of another field that this one must equal. */
  preferred: FieldValue[];
  /** Whether no error rule on the field is true with the value filled in. A rule the oracle cannot decide passes. */
  fits(value: FieldValue): boolean;
}

const withoutRows = (field: string) => field.replace(/\[\d+\]/g, '');

// A reference to the field: `["dataModel", "<field>"]`, or `["dataModel", ["argv", 0]]`, since the app passes the
// path of the field being validated as the first positional argument.
const refersTo = (expression: unknown, field: string) =>
  Array.isArray(expression) &&
  expression[0] === 'dataModel' &&
  ((typeof expression[1] === 'string' && withoutRows(expression[1]) === withoutRows(field)) ||
    (Array.isArray(expression[1]) && expression[1][0] === 'argv' && expression[1][1] === 0));

/**
 * The rules of a data type that apply to the field, read for making a value: a field that must not differ from
 * another field (`notEquals` between the two) prefers the other field's value, and every value is checked against the
 * conditions with the expression engine, as the app checks it.
 */
export function valueRules(
  rules: ExpressionValidation[],
  field: string,
  facts: Facts,
  dataType: string,
): ValueRules | undefined {
  const own = rules.filter(
    (rule) => rule.severity === 'error' && withoutRows(rule.field) === withoutRows(field),
  );
  if (own.length === 0) {
    return undefined;
  }
  const model = facts.data?.models[dataType];
  const preferred = own.flatMap(({ condition }) => {
    if (!Array.isArray(condition) || condition[0] !== 'notEquals') {
      return [];
    }
    const [, left, right] = condition;
    const other = refersTo(left, field) ? right : refersTo(right, field) ? left : undefined;
    if (!Array.isArray(other) || other[0] !== 'dataModel' || typeof other[1] !== 'string') {
      return [];
    }
    const value = readField(model, other[1]);
    return value === null || value === undefined || value === '' ? [] : [value as FieldValue];
  });
  const fits = (value: FieldValue) => {
    const data = {
      ...facts.data,
      models: { ...facts.data?.models, [dataType]: withField(model, field, value) },
    };
    const withValue: Facts = { ...facts, data, positionalArguments: [field] };
    return own.every(({ condition }) => {
      try {
        const outcome = evaluate(condition, withValue);
        return isUnknown(outcome) || outcome !== true;
      } catch {
        return true;
      }
    });
  };
  return { preferred, fits };
}
