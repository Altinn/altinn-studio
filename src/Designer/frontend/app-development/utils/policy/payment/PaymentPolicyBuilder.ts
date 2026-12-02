import { type Policy, type Action, type PolicyRule } from '../types';

const ruleIdTaskSegment = ':ruleid:';

export class PaymentPolicyBuilder {
  constructor(
    private readonly org: string,
    private readonly app: string,
  ) {}

  public getDefaultPaymentPolicy(taskId: string): Policy {
    return this.buildPaymentPolicy(taskId);
  }

  public getPolicyRuleIds(taskId: string): string[] {
    return [this.buildRuleId(taskId), this.buildServiceOwnerRuleId(taskId)];
  }

  // Saving in the Policy tab rewrites rule ids to "urn:altinn:example:ruleid:<last segment>", so match the ending.
  // The resource check keeps a task whose id ends with "-service-owner" from matching another task's rule.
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

  private buildPaymentPolicy(taskId: string): Policy {
    return {
      rules: [this.buildPaymentRule(taskId), this.buildServiceOwnerConfirmRule(taskId)],
    };
  }

  private buildPaymentRule(taskId: string): PolicyRule {
    return {
      ruleId: this.buildRuleId(taskId),
      description: this.ruleDescription,
      subject: this.defaultSubjects,
      actions: this.getDefaultActions,
      resources: [this.buildResources(taskId)],
    };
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

  // The same roles that the app template gives access to the instance.
  private get defaultSubjects(): Array<string> {
    return ['urn:altinn:rolecode:priv', 'urn:altinn:rolecode:dagl'];
  }

  private get getDefaultActions(): Array<Action> {
    return ['read', 'pay', 'confirm', 'reject'];
  }

  private get ruleDescription(): string {
    return `Rule that defines that user with specified role(s) can pay, reject and confirm for ${this.org}/${this.app} when it is in payment task`;
  }

  private buildRuleId(taskId: string): string {
    return `urn:altinn:resource:app_${this.org}_${this.app}:policyid:1${ruleIdTaskSegment}${taskId}`;
  }

  private buildServiceOwnerRuleId(taskId: string): string {
    return `${this.buildRuleId(taskId)}-service-owner`;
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
