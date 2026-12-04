import { describe, expect, it } from 'vitest';
import { PaymentPolicyBuilder } from './PaymentPolicyBuilder';
import type { Policy } from '../../../utils/policy/types';

const org = 'testOrg';
const app = 'testApp';
const taskId = 'testTaskId';
const serviceOwnerSubject = 'urn:altinn:org:[org]';

describe('DefaultPaymentPolicyBuilder', () => {
  it('should build a default payment policy based on org, app and taskId as input parameters', () => {
    const expectedOutputData: Policy = {
      rules: [
        {
          ruleId: 'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testTaskId',
          description:
            'Rule that defines that user with specified role(s) can pay, reject and confirm for testOrg/testApp when it is in payment task',
          subject: ['urn:altinn:rolecode:priv', 'urn:altinn:rolecode:dagl'],
          actions: ['read', 'pay', 'confirm', 'reject'],
          resources: [
            ['urn:altinn:org:testOrg', 'urn:altinn:app:testApp', 'urn:altinn:task:testTaskId'],
          ],
        },
        {
          ruleId:
            'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testTaskId-service-owner',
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

    const policy = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    expect(policy).toEqual(expectedOutputData);
  });

  it('gives every rule a subject', () => {
    const { rules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    rules.forEach((rule) => expect(rule.subject).not.toHaveLength(0));
  });

  // The payment webhook moves the process on as the service owner with the confirm action.
  it('lets the service owner confirm in the payment task and do nothing else there', () => {
    const { rules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    const serviceOwnerActions = rules
      .filter((rule) => rule.subject.includes(serviceOwnerSubject))
      .flatMap((rule) => rule.actions);
    expect(serviceOwnerActions).toEqual(['confirm']);
  });

  it('gives end users only the roles from the app template', () => {
    const { rules } = new PaymentPolicyBuilder(org, app).getDefaultPaymentPolicy(taskId);
    const endUserSubjects = rules
      .filter((rule) => rule.actions.includes('pay'))
      .flatMap((rule) => rule.subject);
    expect(endUserSubjects).toEqual(['urn:altinn:rolecode:priv', 'urn:altinn:rolecode:dagl']);
  });

  it('should give the ids of all rules it builds', () => {
    const paymentPolicyBuilder = new PaymentPolicyBuilder(org, app);
    const ruleIds = paymentPolicyBuilder.getPolicyRuleIds(taskId);

    expect(ruleIds).toEqual(
      paymentPolicyBuilder.getDefaultPaymentPolicy(taskId).rules.map((rule) => rule.ruleId),
    );
  });
});
