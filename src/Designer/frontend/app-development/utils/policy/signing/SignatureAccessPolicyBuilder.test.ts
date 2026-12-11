import { describe, expect, it } from 'vitest';
import { SignatureAccessPolicyBuilder } from './SignatureAccessPolicyBuilder';
import { PaymentPolicyBuilder } from '../payment/PaymentPolicyBuilder';

describe('SignatureAccessPolicyBuilder', () => {
  it('grants signature-access to the service owner for the whole app', () => {
    const rule = new SignatureAccessPolicyBuilder('ttd', 'my-app').getSignatureAccessRule();

    expect(rule).toEqual({
      ruleId: 'urn:altinn:resource:app_ttd_my-app:policyid:1:ruleid:service-owner@signature-access',
      description: 'Rule that gives the service owner access to the signatures in ttd/my-app',
      subject: ['urn:altinn:org:[org]'],
      actions: ['signature-access'],
      resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
    });
  });

  it('has a rule id that no task rule can have, even for a task named signature-access', () => {
    const signingRuleId = new SignatureAccessPolicyBuilder('ttd', 'my-app').getRuleId();
    const paymentRuleId = new PaymentPolicyBuilder('ttd', 'my-app').getPolicyRuleId(
      'signature-access',
    );

    expect(signingRuleId).not.toEqual(paymentRuleId);
    expect(signingRuleId.endsWith(paymentRuleId.slice(paymentRuleId.lastIndexOf(':ruleid:')))).toBe(
      false,
    );
  });
});
