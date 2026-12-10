import { describe, expect, it, vi } from 'vitest';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import type { OnProcessTaskEvent } from '@altinn/process-editor/types/OnProcessTask';
import { OnProcessTaskAddHandler, AllowedContributor } from './OnProcessTaskAddHandler';
import type { TaskEvent } from '@altinn/process-editor/types/TaskEvent';
import type { BpmnTaskType } from '@altinn/process-editor/types/BpmnTaskType';
import { app, org } from '@designer/testing/testids';
import {
  getMockBpmnElementForTask,
  mockBpmnElementForSigningTaskWithPdf,
  mockBpmnElementForUserControlledSigningTask,
  mockSigneeStatesDataTypeId,
  mockSigningPdfDataTypeId,
} from '../../test/mocks/bpmnDetailsMock';
import type { BpmnBusinessObjectEditor } from '@altinn/process-editor/types/BpmnBusinessObjectEditor';

const addLayoutSetMock = vi.fn();
const addApplicationPolicyRuleMock = vi.fn((): Promise<unknown> => Promise.resolve());
const addDataTypeToAppMetadataMock = vi.fn((): Promise<unknown> => Promise.resolve());

const emptyPolicy: Policy = {
  requiredAuthenticationLevelOrg: '3',
  requiredAuthenticationLevelEndUser: '3',
  rules: [],
};
const getLatestPolicyMock = vi.fn((): Promise<Policy | undefined> =>
  Promise.resolve({ ...emptyPolicy, rules: [signatureAccessRule] }),
);
const getDataTypeTaskIdsMock = vi.fn((): Promise<string[] | undefined> =>
  Promise.resolve([testElementId]),
);
const requireActionOnDataTypeMock = vi.fn((): Promise<unknown> => Promise.resolve());

const createOnProcessTaskHandler = (
  currentPolicy: Policy | undefined = emptyPolicy,
  signatureAccessSupported: boolean = true,
) =>
  new OnProcessTaskAddHandler(
    org,
    app,
    currentPolicy,
    signatureAccessSupported,
    addLayoutSetMock,
    addApplicationPolicyRuleMock,
    getLatestPolicyMock,
    getDataTypeTaskIdsMock,
    requireActionOnDataTypeMock,
    addDataTypeToAppMetadataMock,
  );

const testElementId = 'testElementId';

const expectedSignatureDataType = {
  allowedContributors: [AllowedContributor.AppOwned],
  actionRequiredToRead: 'signature-access',
  actionRequiredToWrite: 'signature-access',
  dataTypeId: 'signatureInformation-1234',
  minCount: 1,
  maxCount: 0,
};

const expectedUnprotectedSignatureDataType = {
  allowedContributors: [AllowedContributor.AppOwned],
  dataTypeId: 'signatureInformation-1234',
  minCount: 1,
  maxCount: 0,
};

const waitForPendingRequests = (): Promise<void> =>
  new Promise((resolve) => setTimeout(resolve, 0));

const signatureAccessRule: PolicyRule = {
  ruleId:
    'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:service-owner@signature-access',
  description: 'Rule that gives the service owner access to the signatures in testOrg/testApp',
  subject: ['urn:altinn:org:[org]'],
  actions: ['signature-access'],
  resources: [['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
};
const paymentRule: PolicyRule = {
  actions: ['read', 'pay', 'confirm', 'reject'],
  description:
    'Rule that defines that user with specified role(s) can pay, reject and confirm for testOrg/testApp when it is in payment task',
  resources: [
    ['urn:altinn:org:testOrg', 'urn:altinn:app:testApp', 'urn:altinn:task:testElementId'],
  ],
  ruleId: 'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testElementId',
  subject: [],
};

const defaultLayoutSetConfig = {
  id: testElementId,
  taskId: testElementId,
};

const createTaskEvent = (businessObject?: BpmnBusinessObjectEditor): TaskEvent =>
  ({
    element: {
      id: testElementId,
      businessObject: {
        ...(businessObject || {}),
      },
    },
  }) as TaskEvent;

describe('OnProcessTaskAddHandler', () => {
  it('should add layoutSet when data-task is added', () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    onProcessTaskAddHandler.handleOnProcessTaskAdd({
      taskEvent: createTaskEvent(getMockBpmnElementForTask('data').businessObject),
      taskType: 'data',
    });

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'data',
    });
    expect(addLayoutSetMock).toHaveBeenCalledTimes(1);
    expect(addDataTypeToAppMetadataMock).not.toHaveBeenCalled();
    expect(addApplicationPolicyRuleMock).not.toHaveBeenCalled();
  });

  it.each([
    ['the placeholders', ['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]']],
    ['the app name', [`urn:altinn:org:${org}`, `urn:altinn:app:${app}`]],
    [
      'this task',
      ['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]', `urn:altinn:task:${testElementId}`],
    ],
  ])('adds no rule when an existing rule grants signature-access for %s', async (_, resource) => {
    const existingRule: PolicyRule = {
      ...signatureAccessRule,
      ruleId: 'custom',
      resources: [resource],
    };

    createOnProcessTaskHandler({ ...emptyPolicy, rules: [existingRule] }).handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });

    expect(addApplicationPolicyRuleMock).not.toHaveBeenCalled();
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedSignatureDataType,
      taskId: testElementId,
    });
  });

  it.each([
    ['another app, as in a copied app', [`urn:altinn:org:${org}`, 'urn:altinn:app:original-app']],
    ['another task', ['urn:altinn:org:[ORG]', 'urn:altinn:app:[APP]', 'urn:altinn:task:OtherTask']],
  ])(
    'adds the rule and then requires signature-access when the existing rule is for %s',
    async (_, resource) => {
      const existingRule: PolicyRule = {
        ...signatureAccessRule,
        ruleId: 'custom',
        resources: [resource],
      };

      createOnProcessTaskHandler({ ...emptyPolicy, rules: [existingRule] }).handleOnProcessTaskAdd({
        taskType: 'signing',
        taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
      });

      expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
        ...expectedUnprotectedSignatureDataType,
        taskId: testElementId,
      });
      await waitForPendingRequests();
      expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(signatureAccessRule);
      expect(getDataTypeTaskIdsMock).toHaveBeenCalledWith('signatureInformation-1234');
      expect(requireActionOnDataTypeMock).toHaveBeenCalledWith(
        'signatureInformation-1234',
        'signature-access',
      );
    },
  );

  it('adds the rule when the policy could not be loaded', () => {
    createOnProcessTaskHandler(undefined).handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });

    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(signatureAccessRule);
  });

  it('looks up the data types only after they have been added', async () => {
    let finishAdding: () => void = () => {};
    addDataTypeToAppMetadataMock.mockReturnValueOnce(
      new Promise<void>((resolve) => {
        finishAdding = resolve;
      }),
    );

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();
    expect(getDataTypeTaskIdsMock).not.toHaveBeenCalled();

    finishAdding();
    await waitForPendingRequests();
    expect(requireActionOnDataTypeMock).toHaveBeenCalled();
  });

  it('requires nothing when the task was removed before the rule was saved', async () => {
    getDataTypeTaskIdsMock.mockResolvedValueOnce(undefined);

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(requireActionOnDataTypeMock).not.toHaveBeenCalled();
  });

  it('checks the grant for the task the data types are bound to after a rename', async () => {
    const ruleForRenamedTask: PolicyRule = {
      ...signatureAccessRule,
      resources: [[...signatureAccessRule.resources[0], 'urn:altinn:task:RenamedTask']],
    };
    getLatestPolicyMock.mockResolvedValueOnce({ ...emptyPolicy, rules: [ruleForRenamedTask] });
    getDataTypeTaskIdsMock.mockResolvedValueOnce(['RenamedTask']);

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(requireActionOnDataTypeMock).toHaveBeenCalledWith(
      'signatureInformation-1234',
      'signature-access',
    );
  });

  it('requires nothing when the saved policy still does not grant it for the task', async () => {
    const narrowedRule: PolicyRule = {
      ...signatureAccessRule,
      resources: [[...signatureAccessRule.resources[0], 'urn:altinn:task:Task_1']],
    };
    const policyWithNarrowedRule: Policy = { ...emptyPolicy, rules: [narrowedRule] };
    getLatestPolicyMock.mockResolvedValueOnce(policyWithNarrowedRule);

    createOnProcessTaskHandler(policyWithNarrowedRule).handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(signatureAccessRule);
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(requireActionOnDataTypeMock).not.toHaveBeenCalled();
  });

  it.each([
    [
      'the rule cannot be saved',
      () => addApplicationPolicyRuleMock.mockRejectedValueOnce(new Error()),
    ],
    [
      'the policy cannot be read again',
      () => getLatestPolicyMock.mockRejectedValueOnce(new Error()),
    ],
    [
      'the app metadata cannot be read',
      () => getDataTypeTaskIdsMock.mockRejectedValueOnce(new Error()),
    ],
  ])('keeps the data types without signature-access when %s', async (_, fail) => {
    fail();

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(requireActionOnDataTypeMock).not.toHaveBeenCalled();
  });

  it.each(['urn:altinn:org:[Org]', 'urn:altinn:org:[ORG]'])(
    'counts only the placeholders that deploying replaces, here %s',
    async (orgResource) => {
      const rule: PolicyRule = {
        ...signatureAccessRule,
        ruleId: 'custom',
        resources: [[orgResource, 'urn:altinn:app:[APP]']],
      };

      createOnProcessTaskHandler({ ...emptyPolicy, rules: [rule] }).handleOnProcessTaskAdd({
        taskType: 'signing',
        taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
      });

      expect(addApplicationPolicyRuleMock).toHaveBeenCalledTimes(
        orgResource.endsWith('[ORG]') ? 0 : 1,
      );
    },
  );

  it.each([
    ['payment', 'signing'],
    ['signing', 'payment'],
  ] as const)('sends the %s and %s rules separately', (firstTaskType, secondTaskType) => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    for (const taskType of [firstTaskType, secondTaskType]) {
      onProcessTaskAddHandler.handleOnProcessTaskAdd({
        taskType,
        taskEvent: createTaskEvent(getMockBpmnElementForTask(taskType).businessObject),
      });
    }

    expect(addApplicationPolicyRuleMock).toHaveBeenCalledTimes(2);
    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(paymentRule);
    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(signatureAccessRule);
  });

  it('should add layoutSet, dataTypes and default policy when payment task is added', () => {
    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'payment',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('payment').businessObject),
    };

    const onProcessTaskAddHandler = createOnProcessTaskHandler();
    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'payment',
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(2);
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(1, {
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: 'paymentInformation-1234',
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(2, {
      allowedContributors: [AllowedContributor.AppOwned],
      allowedContentTypes: ['application/pdf'],
      dataTypeId: 'paymentReceiptPdf-1234',
      taskId: testElementId,
    });
    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(paymentRule);
  });

  it('should add layoutset and datatype when signing task is added', async () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);
    await waitForPendingRequests();

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'signing',
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(1);
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addApplicationPolicyRuleMock).toHaveBeenCalledWith(signatureAccessRule);
  });

  it('adds signee state and signing PDF data types for delegated signing', async () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(
        mockBpmnElementForUserControlledSigningTask.businessObject as BpmnBusinessObjectEditor,
      ),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);
    await waitForPendingRequests();

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'signing',
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: mockSigneeStatesDataTypeId,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      allowedContentTypes: ['application/pdf'],
      dataTypeId: mockSigningPdfDataTypeId,
      taskId: testElementId,
    });

    expect(addApplicationPolicyRuleMock).toHaveBeenCalledTimes(1);
    expect(requireActionOnDataTypeMock).toHaveBeenCalledTimes(2);
    expect(requireActionOnDataTypeMock).toHaveBeenCalledWith(
      'signatureInformation-1234',
      'signature-access',
    );
    expect(requireActionOnDataTypeMock).toHaveBeenCalledWith(
      mockSigneeStatesDataTypeId,
      'signature-access',
    );
  });

  it('adds a signing PDF data type for signing without delegation', async () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(
        mockBpmnElementForSigningTaskWithPdf.businessObject as BpmnBusinessObjectEditor,
      ),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);
    await waitForPendingRequests();

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(2);
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(1, {
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(2, {
      allowedContributors: ['app:owned'],
      allowedContentTypes: ['application/pdf'],
      dataTypeId: mockSigningPdfDataTypeId,
      taskId: testElementId,
    });
  });

  it('does not add a signee state data type when none is configured', async () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const businessObjectWithoutSigneeStates = {
      extensionElements: {
        values: [
          {
            $type: 'altinn:TaskExtension',
            signatureConfig: {
              signatureDataType: 'signatureInformation-1234',
              signeeProviderId: 'myProvider',
            },
          },
        ],
      },
    } as unknown as BpmnBusinessObjectEditor;

    onProcessTaskAddHandler.handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(businessObjectWithoutSigneeStates),
    });
    await waitForPendingRequests();

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(1);
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
  });

  it('adds the signing data types before the signature access rule is saved', async () => {
    let saveRule: () => void = () => {};
    addApplicationPolicyRuleMock.mockReturnValueOnce(
      new Promise<void>((resolve) => {
        saveRule = resolve;
      }),
    );

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(requireActionOnDataTypeMock).not.toHaveBeenCalled();
    saveRule();
    await waitForPendingRequests();
    expect(requireActionOnDataTypeMock).toHaveBeenCalledWith(
      'signatureInformation-1234',
      'signature-access',
    );
  });

  it('adds the signing data types without signature-access when the rule is not saved, and tries the rule again for the next signing task', async () => {
    addApplicationPolicyRuleMock.mockReturnValueOnce(Promise.reject(new Error('Policy not saved')));

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });
    await waitForPendingRequests();

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });

    createOnProcessTaskHandler().handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });

    expect(addApplicationPolicyRuleMock).toHaveBeenCalledTimes(2);
  });

  it('adds the signing data types without signature-access when the app library does not support it', () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler(emptyPolicy, false);

    onProcessTaskAddHandler.handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(
        mockBpmnElementForUserControlledSigningTask.businessObject as BpmnBusinessObjectEditor,
      ),
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedUnprotectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: mockSigneeStatesDataTypeId,
      taskId: testElementId,
    });
    expect(addApplicationPolicyRuleMock).not.toHaveBeenCalled();
  });

  it.each(['confirmation', 'feedback', 'subformPdf', ''])(
    'does not add layoutSet, dataType or default policy when task type is "%s"',
    (task) => {
      const onProcessTaskAddHandler = createOnProcessTaskHandler();

      onProcessTaskAddHandler.handleOnProcessTaskAdd({
        taskEvent: createTaskEvent(),
        taskType: task as BpmnTaskType,
      });

      expect(addLayoutSetMock).not.toHaveBeenCalled();
      expect(addDataTypeToAppMetadataMock).not.toHaveBeenCalled();
      expect(addApplicationPolicyRuleMock).not.toHaveBeenCalled();
    },
  );
});
