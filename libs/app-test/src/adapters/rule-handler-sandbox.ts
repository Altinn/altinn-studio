import { runInNewContext } from 'node:vm';

import type { RuleFunctionRunner } from '../domain/oracle/legacy-rules.ts';

const TIMEOUT_MILLISECONDS = 1000;

/**
 * Runs the conditional rendering functions in an app's RuleHandler.js, isolated from this process and stopped when
 * one runs too long, since it is code from the app.
 */
export function ruleHandlerRunner(handlerSource: string): RuleFunctionRunner {
  const sandbox: Record<string, unknown> = {};
  runInNewContext(
    `${handlerSource}
    this.handlers = typeof conditionalRuleHandlerObject === 'undefined' ? {} : conditionalRuleHandlerObject;`,
    sandbox,
    { timeout: TIMEOUT_MILLISECONDS },
  );
  return (functionName, input) =>
    runInNewContext(
      'handlers[functionName](input)',
      Object.assign(sandbox, { functionName, input }),
      {
        timeout: TIMEOUT_MILLISECONDS,
      },
    );
}
