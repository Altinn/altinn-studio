import { describe, expect, it } from 'vitest';
import { PaymentPolicyBuilder } from './PaymentPolicyBuilder';
import type { Policy } from '../../../utils/policy/types';

const org = 'testOrg';
const app = 'testApp';
const taskId = 'testTaskId';
const serviceOwnerSubject = 'urn:altinn:org:[org]';

describe('PaymentPolicyBuilder', () => {
  it('builds a rule that lets the service owner confirm in the payment task', () => {
    const expectedPolicy: Policy = {
      rules: [
        {
          ruleId:
            'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testTaskId@service-owner',
          description:
            'Rule that lets the service owner confirm a completed payment for testOrg/testApp when it is in payment task',
          subject: [serviceOwnerSubject],
          actions: ['confirm'],
          resources: [
            ['urn:altinn:org:testOrg', 'urn:altinn:app:testApp', 'urn:altinn:task:testTaskId'],
          ],
        },
      ],
    };

    expect(new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId)).toEqual(
      expectedPolicy,
    );
  });

  // The developer decides who pays, so a new payment task grants end users nothing.
  it('builds no rule for anyone but the service owner', () => {
    const { rules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    rules.forEach((rule) => expect(rule.subject).toEqual([serviceOwnerSubject]));
  });

  it('gives the service-owner rule an id that no rule of another task can have', () => {
    const paymentPolicyBuilder = new PaymentPolicyBuilder(org, app);
    const [serviceOwnerRule] = paymentPolicyBuilder.getDefaultPaymentPolicy(taskId).rules;

    expect(paymentPolicyBuilder.getPolicyRuleIds(`${taskId}-service-owner`)).not.toContain(
      serviceOwnerRule.ruleId,
    );
  });

  it('gives the ids of the rules it builds and of the end-user rule older apps have', () => {
    const paymentPolicyBuilder = new PaymentPolicyBuilder(org, app);

    expect(paymentPolicyBuilder.getPolicyRuleIds(taskId)).toEqual([
      'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testTaskId',
      ...paymentPolicyBuilder.getDefaultPaymentPolicy(taskId).rules.map((rule) => rule.ruleId),
    ]);
  });
});
