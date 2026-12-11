import { describe, expect, it } from 'vitest';
import type { PolicyRule } from 'app-shared/types/Policy';
import { canUsersPayInTask } from './canUsersPayInTask';
import { PaymentPolicyBuilder } from './PaymentPolicyBuilder';

const org = 'testOrg';
const app = 'testApp';
const taskId = 'Task_1';
const scope = { org, app, taskId };
const appResources = ['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]'];

const createRule = (rule: Partial<PolicyRule>): PolicyRule => ({
  ruleId: 'urn:altinn:example:ruleid:1',
  description: '',
  subject: ['urn:altinn:rolecode:dagl'],
  actions: ['read', 'pay', 'confirm', 'reject'],
  resources: [[...appResources, `urn:altinn:task:${taskId}`]],
  ...rule,
});

describe('canUsersPayInTask', () => {
  it('returns false when no rule grants pay', () => {
    expect(canUsersPayInTask([createRule({ actions: ['read', 'write'] })], scope)).toBe(false);
  });

  it('returns true when a rule grants pay in the task', () => {
    expect(canUsersPayInTask([createRule({})], scope)).toBe(true);
  });

  it('returns false when a rule grants only pay', () => {
    expect(canUsersPayInTask([createRule({ actions: ['pay'] })], scope)).toBe(false);
  });

  it('returns true when the four actions are spread over two rules', () => {
    const rules = [
      createRule({ actions: ['read'], resources: [appResources] }),
      createRule({ subject: ['urn:altinn:rolecode:priv'], actions: ['pay', 'confirm', 'reject'] }),
    ];
    expect(canUsersPayInTask(rules, scope)).toBe(true);
  });

  it('returns false when one of the four actions is granted only to the service owner', () => {
    const { rules: serviceOwnerRules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(
      taskId,
    );
    const rules = [...serviceOwnerRules, createRule({ actions: ['read', 'pay', 'reject'] })];
    expect(canUsersPayInTask(rules, scope)).toBe(false);
  });

  it('returns true when a rule grants pay in the whole app', () => {
    expect(canUsersPayInTask([createRule({ resources: [appResources] })], scope)).toBe(true);
  });

  it('returns true when the rule names the app by its org and name', () => {
    const resources = [
      'urn:altinn:org:testOrg',
      'urn:altinn:app:testApp',
      `urn:altinn:task:${taskId}`,
    ];
    expect(canUsersPayInTask([createRule({ resources: [resources] })], scope)).toBe(true);
  });

  it('returns true when the rule names the app with lower-case placeholders', () => {
    const resources = ['urn:altinn:org:[org]', 'urn:altinn:app:[app]', `urn:altinn:task:${taskId}`];
    expect(canUsersPayInTask([createRule({ resources: [resources] })], scope)).toBe(true);
  });

  it('returns false when the rule names the org in another case, since the policy compares it exactly', () => {
    const resources = ['urn:altinn:org:TESTORG', 'urn:altinn:app:testApp'];
    expect(canUsersPayInTask([createRule({ resources: [resources] })], scope)).toBe(false);
  });

  it('returns true when a rule grants pay to an access package', () => {
    const rule = createRule({ subject: [], accessPackages: ['urn:altinn:accesspackage:skatt'] });
    expect(canUsersPayInTask([rule], scope)).toBe(true);
  });

  it.each(['urn:altinn:org:[org]', 'urn:altinn:org:testorg'])(
    'returns false when only the service owner (%s) may pay',
    (serviceOwnerSubject) => {
      const rule = createRule({ subject: [serviceOwnerSubject] });
      expect(canUsersPayInTask([rule], scope)).toBe(false);
    },
  );

  it('returns false for the rule a new payment task gets', () => {
    const { rules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    expect(canUsersPayInTask(rules, scope)).toBe(false);
  });

  it.each([
    ['another task', [...appResources, 'urn:altinn:task:Task_2']],
    ['an end event', [...appResources, 'urn:altinn:end-event:EndEvent_1']],
    ['another app', ['urn:altinn:org:otherOrg', 'urn:altinn:app:otherApp']],
  ])('returns false when the rule grants pay only in %s', (_, resources) => {
    expect(canUsersPayInTask([createRule({ resources: [resources] })], scope)).toBe(false);
  });
});
