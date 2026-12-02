import {
  PaymentPolicyBuilder,
  SIGNATURE_ACCESS_ACTION,
  SignatureAccessPolicyBuilder,
} from 'app-development/utils/policy';
import type { OnProcessTaskEvent } from '../types/OnProcessTask';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import type { AddLayoutSetMutation } from 'app-development/hooks/mutations/useAddLayoutSetMutation';
import type { BpmnTaskType as LayoutSetTaskType } from 'app-shared/types/BpmnTaskType';
import { TaskUtils } from '../utils/taskUtils';

export enum AllowedContributor {
  AppOwned = 'app:owned',
}

type DataTypeSettings = {
  allowedContentTypes?: string[];
  minCount?: number;
  maxCount?: number;
  actionRequiredToRead?: string;
  actionRequiredToWrite?: string;
};

type SigningDataTypeIds = {
  signatureDataType?: string;
  signingPdfDataType?: string;
  signeeStatesDataTypeId?: string;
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
    private readonly signatureAccessSupported: boolean,
    private readonly addLayoutSet: AddLayoutSetMutation,
    private readonly addApplicationPolicyRule: (rule: PolicyRule) => Promise<unknown>,
    private readonly isTaskInProcess: (taskId: string) => boolean,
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
      paymentPolicy.rules.forEach((rule) => this.addApplicationPolicyRule(rule).catch(() => {}));
    }

    if (taskType === 'signing') {
      this.addSigningDataTypes(id, taskExtension?.signatureConfig);
    }
  }

  // The signature data types require signature-access only once the policy grants it to the service owner for this
  // task, so that a failed rule leaves them readable as before. The task may be gone by the time the rule is saved.
  private addSigningDataTypes(
    taskId: string,
    signatureConfig: SigningDataTypeIds | undefined,
  ): void {
    const addDataTypes = (requireSignatureAccess: boolean): void => {
      const access = requireSignatureAccess ? signatureAccess : {};
      this.addDataType(signatureConfig?.signatureDataType, taskId, {
        minCount: 1,
        maxCount: 0,
        ...access,
      });
      this.addDataType(signatureConfig?.signingPdfDataType, taskId, {
        allowedContentTypes: ['application/pdf'],
      });
      this.addDataType(signatureConfig?.signeeStatesDataTypeId, taskId, access);
    };

    if (!this.signatureAccessSupported) {
      addDataTypes(false);
    } else if (this.policyGrantsSignatureAccess(taskId)) {
      addDataTypes(true);
    } else {
      this.addApplicationPolicyRule(
        new SignatureAccessPolicyBuilder(this.org, this.app).getSignatureAccessRule(),
      ).then(
        () => {
          if (this.isTaskInProcess(taskId)) addDataTypes(true);
        },
        () => {
          if (this.isTaskInProcess(taskId)) addDataTypes(false);
        },
      );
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

  private policyGrantsSignatureAccess(taskId: string): boolean {
    return (this.currentPolicy?.rules ?? []).some(
      (rule) =>
        rule.actions?.includes(SIGNATURE_ACCESS_ACTION) &&
        rule.subject?.some((subject) => this.isServiceOwner(subject)) &&
        rule.resources?.some((resource) => this.coversTask(resource, taskId)),
    );
  }

  private isServiceOwner(subject: string): boolean {
    const serviceOwners = [`urn:altinn:org:${this.org}`, 'urn:altinn:org:[org]'];
    return serviceOwners.some((owner) => owner.toLowerCase() === subject.toLowerCase());
  }

  // A resource covers the task when it names this app, by name or placeholder, and no other task.
  private coversTask(resource: string[], taskId: string): boolean {
    const names = (prefix: string, name: string, placeholder: string) => (value: string) =>
      value === `${prefix}${name}` || value.toLowerCase() === `${prefix}${placeholder}`;
    const namesOrg = names('urn:altinn:org:', this.org, '[org]');
    const namesApp = names('urn:altinn:app:', this.app, '[app]');
    const namesTask = (value: string) => value === `urn:altinn:task:${taskId}`;
    return (
      resource.some(namesOrg) &&
      resource.some(namesApp) &&
      resource.every((value) => namesOrg(value) || namesApp(value) || namesTask(value))
    );
  }
}
