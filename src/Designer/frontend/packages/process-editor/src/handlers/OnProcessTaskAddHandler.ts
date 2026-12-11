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
    private readonly getLatestPolicy: () => Promise<Policy | undefined>,
    private readonly getDataTypeTaskIds: (dataTypeId: string) => Promise<string[] | undefined>,
    private readonly requireActionOnDataType: (
      dataTypeId: string,
      action: string,
    ) => Promise<unknown>,
    private readonly addDataTypeToAppMetadata: (
      data: {
        dataTypeId: string;
        taskId: string;
        allowedContributors?: string[];
      } & DataTypeSettings,
    ) => Promise<unknown>,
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

  // The data types are added at once, so that the task has them even if the editor or the page closes before the policy
  // rule is saved. They require signature-access once the saved policy grants it to the service owner for the tasks they
  // are bound to then, which follows a rename; a removed task's data types are gone. The server keeps a rule whose id is
  // already there, even one that has been narrowed, so the policy is read again after the rule is sent.
  private addSigningDataTypes(
    taskId: string,
    signatureConfig: SigningDataTypeIds | undefined,
  ): void {
    const requireSignatureAccess =
      this.signatureAccessSupported && this.policyGrantsSignatureAccess(this.currentPolicy, taskId);
    const access = requireSignatureAccess ? signatureAccess : {};
    const added = Promise.all([
      this.addDataType(signatureConfig?.signatureDataType, taskId, {
        minCount: 1,
        maxCount: 0,
        ...access,
      }),
      this.addDataType(signatureConfig?.signingPdfDataType, taskId, {
        allowedContentTypes: ['application/pdf'],
      }),
      this.addDataType(signatureConfig?.signeeStatesDataTypeId, taskId, access),
    ]);

    const signatureDataType = signatureConfig?.signatureDataType;
    if (!this.signatureAccessSupported || requireSignatureAccess || !signatureDataType) return;
    const protectedDataTypeIds = [
      signatureDataType,
      signatureConfig?.signeeStatesDataTypeId,
    ].filter((dataTypeId): dataTypeId is string => !!dataTypeId);
    this.addApplicationPolicyRule(
      new SignatureAccessPolicyBuilder(this.org, this.app).getSignatureAccessRule(),
    )
      .then(async () => {
        const [policy] = await Promise.all([this.getLatestPolicy(), added]);
        const boundTaskIds = await this.getDataTypeTaskIds(signatureDataType);
        const isGranted =
          !!boundTaskIds?.length &&
          boundTaskIds.every((boundTaskId) =>
            this.policyGrantsSignatureAccess(policy, boundTaskId),
          );
        if (!isGranted) return;
        await Promise.all(
          protectedDataTypeIds.map((dataTypeId) =>
            this.requireActionOnDataType(dataTypeId, SIGNATURE_ACCESS_ACTION),
          ),
        );
      })
      .catch(() => {});
  }

  private addDataType(
    dataTypeId: string | undefined,
    taskId: string,
    settings: DataTypeSettings = {},
  ): Promise<unknown> {
    if (!dataTypeId) return Promise.resolve();
    return this.addDataTypeToAppMetadata({
      dataTypeId,
      taskId,
      allowedContributors: [AllowedContributor.AppOwned],
      ...settings,
    }).catch(() => {});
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
