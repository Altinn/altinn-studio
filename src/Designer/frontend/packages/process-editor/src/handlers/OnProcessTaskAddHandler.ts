import {
  PaymentPolicyBuilder,
  SIGNATURE_ACCESS_ACTION,
  SignatureAccessPolicyBuilder,
} from 'app-development/utils/policy';
import type { OnProcessTaskEvent } from '../types/OnProcessTask';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import type { ApplicationMetadata } from 'app-shared/types/ApplicationMetadata';
import type { AddLayoutSetMutation } from 'app-development/hooks/mutations/useAddLayoutSetMutation';
import type { BpmnTaskType as LayoutSetTaskType } from 'app-shared/types/BpmnTaskType';
import { TaskUtils } from '../utils/taskUtils';

export enum AllowedContributor {
  AppOwned = 'app:owned',
}

type DataTypeSettings = {
  allowedContentTypes?: string[];
  minCount?: number;
  actionRequiredToRead?: string;
  actionRequiredToWrite?: string;
};

const signatureAccess: DataTypeSettings = {
  actionRequiredToRead: SIGNATURE_ACCESS_ACTION,
  actionRequiredToWrite: SIGNATURE_ACCESS_ACTION,
};

export class OnProcessTaskAddHandler {
  constructor(
    private readonly org: string,
    private readonly app: string,
    private readonly currentPolicy: Policy | undefined,
    private readonly appMetadata: ApplicationMetadata | undefined,
    private readonly addLayoutSet: AddLayoutSetMutation,
    private readonly addApplicationPolicyRule: (rule: PolicyRule) => void,
    private readonly addDataTypeToAppMetadata: (
      data: {
        dataTypeId: string;
        taskId: string;
        allowedContributors?: string[];
      } & DataTypeSettings,
    ) => void,
  ) {}

  public handleOnProcessTaskAdd({ taskEvent, taskType }: OnProcessTaskEvent): void {
    if (taskType !== 'data' && taskType !== 'payment' && taskType !== 'signing') return;

    const { id, businessObject } = taskEvent.element;
    this.addLayoutSet({
      taskType: taskType as LayoutSetTaskType,
      layoutSetConfig: { id, taskId: id },
    });
    const taskExtension = TaskUtils.getTaskExtensionFromBusinessObject(businessObject);

    if (taskType === 'payment') {
      const paymentConfig = taskExtension?.paymentConfig;
      this.addDataType(paymentConfig?.paymentDataType, id);
      this.addDataType(paymentConfig?.paymentReceiptPdfDataType, id, {
        allowedContentTypes: ['application/pdf'],
      });

      const paymentPolicy = new PaymentPolicyBuilder(this.org, this.app).getDefaultPaymentPolicy(
        id,
      );
      paymentPolicy.rules.forEach((rule) => this.addApplicationPolicyRule(rule));
    }

    if (taskType === 'signing') {
      const signatureConfig = taskExtension?.signatureConfig;
      this.addDataType(signatureConfig?.signatureDataType, id, { minCount: 1, ...signatureAccess });
      this.addDataType(signatureConfig?.signingPdfDataType, id, {
        allowedContentTypes: ['application/pdf'],
      });
      this.addDataType(signatureConfig?.signeeStatesDataTypeId, id, signatureAccess);
      this.addSignatureAccessRule();
    }
  }

  private addDataType(
    dataTypeId: string | undefined,
    taskId: string,
    settings: DataTypeSettings = {},
  ): void {
    if (!dataTypeId) return;
    this.addDataTypeToAppMetadata({
      dataTypeId,
      taskId,
      allowedContributors: [AllowedContributor.AppOwned],
      ...settings,
    });
  }

  // The service owner may have narrowed or removed the rule after the first signing task, so it is added only to an
  // app that has neither signature-access rules nor data that requires signature-access.
  private addSignatureAccessRule(): void {
    if (this.policyMentionsSignatureAccess() || this.appRequiresSignatureAccess()) return;
    this.addApplicationPolicyRule(
      new SignatureAccessPolicyBuilder(this.org, this.app).getSignatureAccessRule(),
    );
  }

  private policyMentionsSignatureAccess(): boolean {
    return (this.currentPolicy?.rules ?? []).some((rule) =>
      rule.actions?.includes(SIGNATURE_ACCESS_ACTION),
    );
  }

  private appRequiresSignatureAccess(): boolean {
    return (this.appMetadata?.dataTypes ?? []).some(
      (dataType) =>
        dataType.actionRequiredToRead === SIGNATURE_ACCESS_ACTION ||
        dataType.actionRequiredToWrite === SIGNATURE_ACCESS_ACTION,
    );
  }
}
