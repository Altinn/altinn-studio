import { describe, expect, it } from 'vitest';
import { SignatureAccessPolicyBuilder } from './SignatureAccessPolicyBuilder';

describe('SignatureAccessPolicyBuilder', () => {
  it('grants signature-access to the service owner for the whole app', () => {
    const rule = new SignatureAccessPolicyBuilder('ttd', 'my-app').getSignatureAccessRule();

    expect(rule).toEqual({
      ruleId: 'urn:altinn:resource:app_ttd_my-app:policyid:1:ruleid:signature-access',
      description: 'Rule that gives the service owner access to the signatures in ttd/my-app',
      subject: ['urn:altinn:org:[org]'],
      actions: ['signature-access'],
      resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
    });
  });
});
