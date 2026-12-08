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
import type { TaskEvent } from '../types/TaskEvent';

type TaskElement = TaskEvent['element'];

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
    private readonly getLatestPolicy: () => Promise<Policy | undefined>,
    private readonly trackTaskId: (task: TaskElement) => () => Promise<string | undefined>,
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
      this.addSigningDataTypes(taskEvent.element, taskExtension?.signatureConfig);
    }
  }

  // The signature data types require signature-access only when the saved policy grants it to the service owner for
  // this task. The server keeps a rule whose id is already there, even one that has been narrowed, so the policy is read
  // again after the rule is sent. The task may have been renamed or removed by then.
  private addSigningDataTypes(
    task: TaskElement,
    signatureConfig: SigningDataTypeIds | undefined,
  ): void {
    const addDataTypes = (taskId: string, requireSignatureAccess: boolean): void => {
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
      addDataTypes(task.id, false);
    } else if (this.policyGrantsSignatureAccess(this.currentPolicy, task.id)) {
      addDataTypes(task.id, true);
    } else {
      const getTaskId = this.trackTaskId(task);
      this.addApplicationPolicyRule(
        new SignatureAccessPolicyBuilder(this.org, this.app).getSignatureAccessRule(),
      )
        .then(() => this.getLatestPolicy())
        .catch((): undefined => undefined)
        .then(async (policy) => {
          const taskId = await getTaskId();
          if (taskId) addDataTypes(taskId, this.policyGrantsSignatureAccess(policy, taskId));
        });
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

  private policyGrantsSignatureAccess(policy: Policy | undefined, taskId: string): boolean {
    return (policy?.rules ?? []).some(
      (rule) =>
        rule.actions?.includes(SIGNATURE_ACCESS_ACTION) &&
        rule.subject?.some((subject) => this.isServiceOwner(subject)) &&
        rule.resources?.some((resource) => this.coversTask(resource, taskId)),
    );
  }

  // Deploying the policy replaces only these spellings of the placeholders.
  private isServiceOwner(subject: string): boolean {
    return (
      subject.toLowerCase() === `urn:altinn:org:${this.org}`.toLowerCase() ||
      ['urn:altinn:org:[org]', 'urn:altinn:org:[ORG]'].includes(subject)
    );
  }

  // A resource covers the task when it names this app, by name or placeholder, and no other task.
  private coversTask(resource: string[], taskId: string): boolean {
    const names = (prefix: string, name: string, placeholder: string) => (value: string) =>
      [name, placeholder.toLowerCase(), placeholder.toUpperCase()].some(
        (allowed) => value === `${prefix}${allowed}`,
      );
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
