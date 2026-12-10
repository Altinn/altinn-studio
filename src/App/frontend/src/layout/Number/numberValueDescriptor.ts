import { Expressions } from '@app/layout-contract/generated/expressions.generated';

/**
 * Evaluates the value without the NaN the layout contract falls back to. A value that is missing, or that failed to
 * evaluate, is then undefined, and only dividing by zero in the expression gives NaN.
 */
export const numberValueDescriptor = { ...Expressions.Number.value, defaultValue: undefined };
