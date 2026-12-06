import { describe, expect, it, vi } from 'vitest';
import type { Policy } from 'app-shared/types/Policy';
import type { OnProcessTaskEvent } from '@altinn/process-editor-v8/types/OnProcessTask';
import { OnProcessTaskAddHandler, AllowedContributor } from './OnProcessTaskAddHandler';
import type { TaskEvent } from '@altinn/process-editor-v8/types/TaskEvent';
import type { BpmnTaskType } from '@altinn/process-editor-v8/types/BpmnTaskType';
import { app, org } from '@designer/testing/testids';
import { getMockBpmnElementForTask } from '../../test/mocks/bpmnDetailsMock';
import type { BpmnBusinessObjectEditor } from '@altinn/process-editor-v8/types/BpmnBusinessObjectEditor';
import type * as StudioModelerModule from '@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler';

vi.mock('@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler', async () => {
  const actual = await vi.importActual<typeof StudioModelerModule>(
    '@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler',
  );
  return {
    ...actual,
    StudioModeler: vi.fn().mockImplementation(function (args) {
      const instance = new actual.StudioModeler(args);
      instance.getElement = vi.fn().mockReturnValue(instance['element']);
      return instance;
    }),
  };
});

const currentPolicyMock: Policy = {
  requiredAuthenticationLevelOrg: '3',
  requiredAuthenticationLevelEndUser: '3',
  rules: [],
};
const addLayoutSetMock = vi.fn();
const mutateApplicationPolicyMock = vi.fn();
const addDataTypeToAppMetadataMock = vi.fn();

const createOnProcessTaskHandler = (signatureRequirementSupported: boolean = true) =>
  new OnProcessTaskAddHandler(
    org,
    app,
    currentPolicyMock,
    signatureRequirementSupported,
    addLayoutSetMock,
    mutateApplicationPolicyMock,
    addDataTypeToAppMetadataMock,
  );

const testElementId = 'testElementId';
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

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: 'signatureInformation-1234',
      minCount: 1,
      maxCount: 0,
      taskId: testElementId,
    });
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('should add layoutset and datatype when userControlledSigning task is added', () => {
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

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: 'signatureInformation-1234',
      minCount: 1,
      maxCount: 0,
      taskId: testElementId,
    });

    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('does not require a signature when the app library validates before it signs', () => {
    createOnProcessTaskHandler(false).handleOnProcessTaskAdd({
      taskType: 'signing',
      taskEvent: createTaskEvent(getMockBpmnElementForTask('signing').businessObject),
    });

    expect(addDataTypeToAppMetadataMock).toHaveBeenCalledWith({
      allowedContributors: [AllowedContributor.AppOwned],
      dataTypeId: 'signatureInformation-1234',
      maxCount: 0,
      taskId: testElementId,
    });
  });

  it.each(['confirmation', 'feedback'])(
    'should not add layoutSet, dataType or default policy when task type is %s',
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
