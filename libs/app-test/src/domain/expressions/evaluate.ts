import { type CastValue, castTo } from './casting.ts';
import { argumentType, functionDefinitions } from './definitions.ts';
import type { Facts } from './facts.ts';
import { implementations } from './functions/index.ts';
import { validateExpression } from './validation.ts';
import {
  type Expression,
  ExpressionError,
  isExpression,
  isUnknown,
  type Outcome,
  type Value,
  type ValueType,
} from './values.ts';

export interface Scope {
  readonly facts: Facts;
  /** Evaluates an expression the way app-frontend evaluates a component property, such as `hidden`. */
  evaluateProperty(expression: unknown, facts?: Facts): Outcome;
}

export type Implementation = (scope: Scope, ...args: CastValue[]) => Outcome | undefined;

/**
 * Evaluates an expression as app-frontend does. Throws ExpressionError where app-frontend would fail, and returns
 * Unknown where the facts are not enough to decide.
 */
export function evaluate(expression: unknown, facts: Facts): Outcome {
  const errors = validateExpression(expression);
  if (errors.length > 0) {
    throw new ExpressionError(`Invalid expression: ${errors.join('; ')}`);
  }
  return isExpression(expression)
    ? evaluateCall(expression, createScope(facts))
    : (expression as Value);
}

export interface PropertyResult {
  value: Outcome;
  /** Why app-frontend would use the default value instead. */
  error?: string;
}

/** Evaluates a property such as `hidden` or `required`, which app-frontend casts and falls back to its default. */
export function evaluateProperty(
  expression: unknown,
  facts: Facts,
  returnType: ValueType,
  defaultValue: Value,
): PropertyResult {
  try {
    const result = evaluate(expression, facts);
    if (isUnknown(result)) {
      return { value: result };
    }
    if (result === null || result === undefined) {
      return { value: defaultValue };
    }
    return { value: castTo(returnType, result) as Value };
  } catch (error) {
    if (error instanceof ExpressionError) {
      return { value: defaultValue, error: error.message };
    }
    throw error;
  }
}

function createScope(facts: Facts): Scope {
  return {
    facts,
    evaluateProperty: (expression, otherFacts = facts) =>
      evaluateProperty(expression, otherFacts, 'boolean', false).value,
  };
}

function evaluateCall([name, ...rawArgs]: Expression, scope: Scope): Outcome {
  const args: CastValue[] = [];
  for (const [index, rawArg] of rawArgs.entries()) {
    const value = Array.isArray(rawArg)
      ? evaluateCall(rawArg as Expression, scope)
      : (rawArg as Value);
    if (isUnknown(value)) {
      return value;
    }
    args.push(castTo(argumentType(name, index)!, value));
  }
  const result = implementations[name](scope, ...args);
  if (isUnknown(result)) {
    return result;
  }
  return castTo(functionDefinitions[name].returns, result) as Value;
}
