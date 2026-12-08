import { type Policy, type PolicyRule } from '../types';

const ruleIdTaskSegment = ':ruleid:';

export class PaymentPolicyBuilder {
  constructor(
    private readonly org: string,
    private readonly app: string,
  ) {}

  // Only the service owner gets a rule. The developer decides who pays, and the process editor warns until they have.
  public getDefaultPaymentPolicy(taskId: string): Policy {
    return {
      rules: [this.buildServiceOwnerConfirmRule(taskId)],
    };
  }

  // Apps made before the service-owner rule also have an end-user rule whose id ends with the task id.
  public getPolicyRuleIds(taskId: string): string[] {
    return [this.buildRuleId(taskId), this.buildServiceOwnerRuleId(taskId)];
  }

  // Saving in the Policy tab rewrites rule ids to "urn:altinn:example:ruleid:<last segment>", so match the ending.
  // Only a rule that names the task as a resource belongs to it.
  public isPolicyRuleForTask(
    rule: Pick<PolicyRule, 'ruleId' | 'resources'>,
    taskId: string,
  ): boolean {
    const hasMatchingId = this.getPolicyRuleIds(taskId).some((id) =>
      rule.ruleId.endsWith(id.slice(id.lastIndexOf(ruleIdTaskSegment))),
    );
    const taskResource = this.buildTaskResource(taskId);
    return hasMatchingId && rule.resources.some((resources) => resources.includes(taskResource));
  }

  // The app's payment webhook moves the process on with the confirm action as the service owner.
  private buildServiceOwnerConfirmRule(taskId: string): PolicyRule {
    return {
      ruleId: this.buildServiceOwnerRuleId(taskId),
      description: `Rule that lets the service owner confirm a completed payment for ${this.org}/${this.app} when it is in payment task`,
      subject: ['urn:altinn:org:[org]'],
      actions: ['confirm'],
      resources: [this.buildResources(taskId)],
    };
  }

  private buildRuleId(taskId: string): string {
    return `urn:altinn:resource:app_${this.org}_${this.app}:policyid:1${ruleIdTaskSegment}${taskId}`;
  }

  // A task id cannot contain "@", so this id cannot equal the rule id of another task. The Policy tab keeps it whole,
  // since it keeps everything after the last ":".
  private buildServiceOwnerRuleId(taskId: string): string {
    return `${this.buildRuleId(taskId)}@service-owner`;
  }

  private buildResources(taskId: string): string[] {
    return [
      `urn:altinn:org:${this.org}`,
      `urn:altinn:app:${this.app}`,
      this.buildTaskResource(taskId),
    ];
  }

  private buildTaskResource(taskId: string): string {
    return `urn:altinn:task:${taskId}`;
  }
}
