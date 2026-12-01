import { describe, expect, it, vi } from 'vitest';
import type { Policy } from 'app-shared/types/Policy';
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

const currentPolicyMock: Policy = {
  requiredAuthenticationLevelOrg: '3',
  requiredAuthenticationLevelEndUser: '3',
  rules: [],
};
const addLayoutSetMock = vi.fn();
const mutateApplicationPolicyMock = vi.fn();
const addDataTypeToAppMetadataMock = vi.fn();

const createOnProcessTaskHandler = () =>
  new OnProcessTaskAddHandler(
    org,
    app,
    currentPolicyMock,
    addLayoutSetMock,
    mutateApplicationPolicyMock,
    addDataTypeToAppMetadataMock,
  );

const testElementId = 'testElementId';

const expectedSignatureDataType = {
  allowedContributors: [AllowedContributor.AppOwned],
  actionRequiredToRead: 'signature-access',
  actionRequiredToWrite: 'signature-access',
  dataTypeId: 'signatureInformation-1234',
  minCount: 1,
};

const signatureAccessRule = {
  ruleId: 'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:signature-access',
  description: 'Rule that gives the service owner access to the signatures in testOrg/testApp',
  subject: ['urn:altinn:org:[org]'],
  actions: ['signature-access'],
  resources: [['urn:altinn:org:testOrg', 'urn:altinn:app:testApp']],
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
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('should add layoutSet, dataTypes and default policy when payment task is added', () => {
    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'payment',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('payment').businessObject),
    };

    const expectedResponse: Policy = {
      requiredAuthenticationLevelEndUser: '3',
      requiredAuthenticationLevelOrg: '3',
      rules: [
        {
          actions: ['read', 'pay', 'confirm', 'reject'],
          description:
            'Rule that defines that user with specified role(s) can pay, reject and confirm for testOrg/testApp when it is in payment task',
          resources: [
            ['urn:altinn:org:testOrg', 'urn:altinn:app:testApp', 'urn:altinn:task:testElementId'],
          ],
          ruleId: 'urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:testElementId',
          subject: [],
        },
      ],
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
    expect(mutateApplicationPolicyMock).toHaveBeenCalledWith(expectedResponse);
  });

  it('should add layoutset and datatype when signing task is added', () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'signing',
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(1);
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedSignatureDataType,
      taskId: testElementId,
    });
    expect(mutateApplicationPolicyMock).toHaveBeenCalledWith({
      ...currentPolicyMock,
      rules: [signatureAccessRule],
    });
  });

  it('does not add the signature access rule when the policy already has it', () => {
    const onProcessTaskAddHandler = new OnProcessTaskAddHandler(
      org,
      app,
      { ...currentPolicyMock, rules: [signatureAccessRule] },
      addLayoutSetMock,
      mutateApplicationPolicyMock,
      addDataTypeToAppMetadataMock,
    );

    onProcessTaskAddHandler.handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });

    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('adds signee state and signing PDF data types for delegated signing', () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(
        mockBpmnElementForUserControlledSigningTask.businessObject as BpmnBusinessObjectEditor,
      ),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);

    expect(addLayoutSetMock).toHaveBeenCalledWith({
      layoutSetConfig: defaultLayoutSetConfig,
      taskType: 'signing',
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      actionRequiredToRead: 'signature-access',
      actionRequiredToWrite: 'signature-access',
      dataTypeId: mockSigneeStatesDataTypeId,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      allowedContentTypes: ['application/pdf'],
      dataTypeId: mockSigningPdfDataTypeId,
      taskId: testElementId,
    });

    expect(mutateApplicationPolicyMock).toHaveBeenCalledTimes(1);
  });

  it('adds a signing PDF data type for signing without delegation', () => {
    const onProcessTaskAddHandler = createOnProcessTaskHandler();

    const taskMetadata: OnProcessTaskEvent = {
      taskType: 'signing',
      taskEvent: createTaskEvent(
        mockBpmnElementForSigningTaskWithPdf.businessObject as BpmnBusinessObjectEditor,
      ),
    };

    onProcessTaskAddHandler.handleOnProcessTaskAdd(taskMetadata);

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(2);
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(1, {
      ...expectedSignatureDataType,
      taskId: testElementId,
    });
    expect(addDataTypeToAppMetadataMock).toHaveBeenNthCalledWith(2, {
      allowedContributors: ['app:owned'],
      allowedContentTypes: ['application/pdf'],
      dataTypeId: mockSigningPdfDataTypeId,
      taskId: testElementId,
    });
  });

  it('does not add a signee state data type when none is configured', () => {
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

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledTimes(1);
    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      ...expectedSignatureDataType,
      taskId: testElementId,
    });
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
      expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
    },
  );
});
