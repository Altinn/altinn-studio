import { expect, it } from 'vitest';

import { ruleHandlerRunner } from './rule-handler-sandbox.ts';

const handlerSource = `
var conditionalRuleHandlerObject = {
  isMarried: function (obj) { return obj.status === 'gift'; },
  loop: function () { while (true) {} },
};`;

it('runs conditional rendering functions from RuleHandler.js', () => {
  expect(ruleHandlerRunner(handlerSource)('isMarried', { status: 'gift' })).toBe(true);
});

it('stops a function that runs too long', () => {
  expect(() => ruleHandlerRunner(handlerSource)('loop', {})).toThrow(/timed out/);
});
