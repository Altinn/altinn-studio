import { evaluateProperty } from '../expressions/evaluate.ts';
import type { Facts } from '../expressions/facts.ts';
import { isExpression, isUnknown } from '../expressions/values.ts';

// The component properties that limit a value and can be expressions, such as a datepicker's `minDate` set to the
// date in another field.
const LIMITS = ['minDate', 'maxDate'] as const;

/**
 * The component with the limits it declares as expressions evaluated against the app's data, as app-frontend
 * evaluates them, so the value is made inside them. A limit the oracle cannot decide is left out.
 */
export function withDeclaredLimits(
  component: Record<string, unknown>,
  facts: Facts,
): Record<string, unknown> {
  const resolved = { ...component };
  for (const limit of LIMITS) {
    if (!isExpression(component[limit])) {
      continue;
    }
    const { value } = evaluateProperty(component[limit], facts, 'string', null);
    if (typeof value === 'string' && value !== '' && !isUnknown(value)) {
      resolved[limit] = value;
    } else {
      delete resolved[limit];
    }
  }
  return resolved;
}

/** The dates in the data, as `YYYY-MM-DD`, from fields that hold a date or a date and time. */
export function datesIn(data: unknown): string[] {
  if (typeof data === 'string') {
    return /^\d{4}-\d{2}-\d{2}/.test(data) ? [data.slice(0, 10)] : [];
  }
  if (Array.isArray(data)) {
    return data.flatMap(datesIn);
  }
  return typeof data === 'object' && data !== null ? Object.values(data).flatMap(datesIn) : [];
}
