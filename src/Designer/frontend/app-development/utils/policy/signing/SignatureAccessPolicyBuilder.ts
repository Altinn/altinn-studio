import type { PolicyRule } from '../types';

export const SIGNATURE_ACCESS_ACTION = 'signature-access';

export class SignatureAccessPolicyBuilder {
  constructor(
    private readonly org: string,
    private readonly app: string,
  ) {}

  // Rules for a task end in the task's id, and a task id cannot contain "@", so this id cannot be taken for a task's rule.
  public getRuleId(): string {
    return `urn:altinn:resource:app_${this.org}_${this.app}:policyid:1:ruleid:service-owner@${SIGNATURE_ACCESS_ACTION}`;
  }

  // The placeholders, as in the app template, become the app's org and name when the policy is deployed, so the rule
  // keeps applying in a copy of the app.
  public getSignatureAccessRule(): PolicyRule {
    return {
      ruleId: this.getRuleId(),
      description: `Rule that gives the service owner access to the signatures in ${this.org}/${this.app}`,
      subject: ['urn:altinn:org:[org]'],
      actions: [SIGNATURE_ACCESS_ACTION],
      resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
    };
  }
}
