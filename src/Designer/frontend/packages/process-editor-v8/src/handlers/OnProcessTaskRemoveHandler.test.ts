import { describe, expect, it, vi } from 'vitest';
import type { Policy, PolicyRule } from 'app-shared/types/Policy';
import { PaymentPolicyBuilder } from 'app-development/utils/policy';
import type { OnProcessTaskEvent } from '@altinn/process-editor-v8/types/OnProcessTask';
import { OnProcessTaskRemoveHandler } from './OnProcessTaskRemoveHandler';
import type { LayoutSets } from 'app-shared/types/api/LayoutSetsResponse';
import { BpmnTypeEnum } from '@altinn/process-editor-v8/enum/BpmnTypeEnum';
import type { TaskEvent } from '@altinn/process-editor-v8/types/TaskEvent';
import type { BpmnBusinessObjectEditor } from '@altinn/process-editor-v8/types/BpmnBusinessObjectEditor';
import type * as StudioModelerModule from '@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler';
import { app, org } from '@designer/testing/testids';
import type { BpmnTaskType } from '@altinn/process-editor-v8/types/BpmnTaskType';
import { getMockBpmnElementForTask } from '../../test/mocks/bpmnDetailsMock';
import { StudioModeler } from '@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler';
import type { Element } from 'bpmn-js/lib/model/Types';

vi.mock('@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler', async () => {
  const actual = await vi.importActual<typeof StudioModelerModule>(
    '@altinn/process-editor-v8/utils/bpmnModeler/StudioModeler',
  );
  return {
    ...actual,
    StudioModeler: vi.fn().mockImplementation(function (args) {
      const instance = new actual.StudioModeler(args);
      instance.getElement = vi.fn().mockReturnValue(instance['element']);
      instance.getAllTasksByType = vi.fn().mockReturnValue(signingTasks);
      return instance;
    }),
  };
});

const currentPolicyMock: Policy = {
  requiredAuthenticationLevelOrg: '3',
  requiredAuthenticationLevelEndUser: '3',
  rules: [],
};
const layoutSetsMock = [];

const mutateApplicationPolicyMock = vi.fn();
const deleteDataTypeFromAppMetadataMock = vi.fn();
const deleteLayoutSetMock = vi.fn();

const createTaskMetadataMock = (
  taskType: string,
  businessObject?: BpmnBusinessObjectEditor,
): OnProcessTaskEvent => ({
  taskType: taskType as BpmnTaskType,
  taskEvent: {
    element: {
      id: 'testElementId',
      businessObject: {
        ...(businessObject || {}),
      },
    },
  } as TaskEvent,
});

const createSigningTask = (id: string, signatureDataType: string, dataTypes: string[]) => {
  return {
    ...getMockBpmnElementForTask('signing'),
    id,
    businessObject: {
      extensionElements: {
        values: [
          {
            signatureConfig: {
              signatureDataType,
              uniqueFromSignaturesInDataTypes: {
                dataTypes: dataTypes.map((dataType) => ({ dataType })),
              },
            },
            taskType: 'signing',
          },
        ],
      },
    },
  };
};

const signingTasks = [
  createSigningTask('task_1', 'dataType1', []),
  createSigningTask('task_2', 'dataType2', ['dataType1']),
];

const createOnRemoveProcessTaskHandler = ({ currentPolicy, layoutSets }: any) => {
  return new OnProcessTaskRemoveHandler(
    org,
    app,
    currentPolicy || currentPolicyMock,
    layoutSets || layoutSetsMock,
    mutateApplicationPolicyMock,
    deleteDataTypeFromAppMetadataMock,
    deleteLayoutSetMock,
  );
};

describe('OnProcessTaskRemoveHandler', () => {
  it('should remove layoutSet when data-task is deleted', () => {
    const layoutSets: LayoutSets = [
      { id: 'testLayoutSetId', dataType: 'data', taskId: 'testElementId' },
    ];

    const taskMetadata = createTaskMetadataMock('data', {
      id: 'testEventId',
      $type: BpmnTypeEnum.Task,
      extensionElements: undefined,
    });

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteLayoutSetMock).toHaveBeenCalledWith({ layoutSetIdToUpdate: 'testLayoutSetId' });
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
    expect(deleteDataTypeFromAppMetadataMock).not.toHaveBeenCalled();
  });

  describe('when a payment task is removed', () => {
    const taskId = 'testElementId';
    const paymentPolicyBuilder = new PaymentPolicyBuilder(org, app);
    // Apps made before the service-owner rule also have an end-user rule with the task id as its rule id.
    const endUserRuleOfOlderApps = (id: string): PolicyRule => ({
      ruleId: `urn:altinn:resource:app_testOrg_testApp:policyid:1:ruleid:${id}`,
      actions: ['read', 'pay', 'confirm', 'reject'],
      description: 'End-user rule of an older app',
      resources: [['urn:altinn:org:testOrg', 'urn:altinn:app:testApp', `urn:altinn:task:${id}`]],
      subject: [],
    });
    const paymentRules = (id: string): PolicyRule[] => [
      endUserRuleOfOlderApps(id),
      ...paymentPolicyBuilder.getDefaultPaymentPolicy(id).rules,
    ];
    const savedInPolicyTab = (rule: PolicyRule): PolicyRule => ({
      ...rule,
      ruleId: `urn:altinn:example:ruleid:${rule.ruleId.split(':').pop()}`,
    });
    const existingRule: PolicyRule = {
      ruleId: 'existingRuleId',
      actions: ['read'],
      description: 'Simple Existing Rule',
      resources: [],
      subject: [],
    };

    const expectRulesAfterRemoval = (rules: PolicyRule[], expectedRules: PolicyRule[]): void => {
      createOnRemoveProcessTaskHandler({
        currentPolicy: { ...currentPolicyMock, rules },
      }).handleOnProcessTaskRemove(
        createTaskMetadataMock('payment', getMockBpmnElementForTask('payment').businessObject),
      );
      expect(mutateApplicationPolicyMock).toHaveBeenCalledTimes(1);
      expect(mutateApplicationPolicyMock).toHaveBeenCalledWith({
        ...currentPolicyMock,
        rules: expectedRules,
      });
      expect(deleteLayoutSetMock).not.toHaveBeenCalled();
    };

    it('removes both of its rules', () => {
      expectRulesAfterRemoval([...paymentRules(taskId), existingRule], [existingRule]);
    });

    it('removes its rules after they were saved in the Policy tab', () => {
      const rules = paymentRules(taskId).map(savedInPolicyTab);
      expectRulesAfterRemoval([...rules, existingRule], [existingRule]);
    });

    it.each(['Task_2', `${taskId}-service-owner`])(
      'keeps the rules of the payment task %s',
      (otherTaskId) => {
        const otherRules = paymentRules(otherTaskId);
        expectRulesAfterRemoval([...paymentRules(taskId), ...otherRules], otherRules);
      },
    );
  });

  it('should delete layoutSet for payment-task if layoutSet exists', () => {
    const layoutSets: LayoutSets = [
      { id: 'testLayoutSetId', dataType: 'payment', taskId: 'testElementId' },
    ];
    const taskMetadata = createTaskMetadataMock(
      'payment',
      getMockBpmnElementForTask('payment').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteLayoutSetMock).toHaveBeenCalledWith({ layoutSetIdToUpdate: 'testLayoutSetId' });
  });

  it('should remove datatype from app metadata and delete layoutSet when the signing task is deleted', () => {
    const layoutSets: LayoutSets = [
      { id: 'testLayoutSetId', dataType: 'signing', taskId: 'testElementId' },
    ];
    const taskMetadata = createTaskMetadataMock(
      'signing',
      getMockBpmnElementForTask('signing').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteDataTypeFromAppMetadataMock).toHaveBeenCalled();
    expect(deleteLayoutSetMock).toHaveBeenCalledWith({ layoutSetIdToUpdate: 'testLayoutSetId' });
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('should remove both dataTypes from app metadata and delete layoutSet when the payment task is deleted', () => {
    const layoutSets: LayoutSets = [
      { id: 'testLayoutSetId', dataType: 'payment', taskId: 'testElementId' },
    ];

    const taskMetadata = createTaskMetadataMock(
      'payment',
      getMockBpmnElementForTask('payment').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteDataTypeFromAppMetadataMock).toHaveBeenCalledTimes(2);
    expect(deleteLayoutSetMock).toHaveBeenCalledWith({ layoutSetIdToUpdate: 'testLayoutSetId' });
    expect(mutateApplicationPolicyMock).toHaveBeenCalled();
  });

  it('should remove datatype from app metadata and delete layoutSet when the userControlledSigning task is deleted', () => {
    const layoutSets: LayoutSets = [
      { id: 'testLayoutSetId', dataType: 'userControlledSigning', taskId: 'testElementId' },
    ];

    const taskMetadata = createTaskMetadataMock(
      'signing',
      getMockBpmnElementForTask('signing').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);

    expect(deleteDataTypeFromAppMetadataMock).toHaveBeenCalledWith({
      dataTypeId: 'signatureInformation-1234',
    });

    expect(deleteLayoutSetMock).toHaveBeenCalledWith({
      layoutSetIdToUpdate: 'testLayoutSetId',
    });

    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('should remove signature type from tasks when the signing task is deleted', () => {
    const deletedSigningTask = createTaskMetadataMock('signing', signingTasks[0].businessObject);

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({});
    const studioModeler = new StudioModeler(deletedSigningTask as unknown as Element);

    expect(
      studioModeler.getAllTasksByType('bpmn:Task').find((item) => item.id === 'task_2')
        .businessObject.extensionElements.values[0].signatureConfig.uniqueFromSignaturesInDataTypes
        .dataTypes[0].dataType,
    ).toBe('dataType1');

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(deletedSigningTask);

    expect(
      studioModeler.getAllTasksByType('bpmn:Task').find((item) => item.id === 'task_2')
        .businessObject.extensionElements.values[0].signatureConfig.uniqueFromSignaturesInDataTypes
        .dataTypes,
    ).toHaveLength(0);
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
  });

  it('should remove layoutSet when pdf-task is deleted', () => {
    const layoutSets: LayoutSets = [
      { id: 'pdfLayoutSetId', dataType: 'pdf', taskId: 'testElementId' },
    ];
    const taskMetadata = createTaskMetadataMock(
      'pdf',
      getMockBpmnElementForTask('pdf').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({
      layoutSets,
    });

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteLayoutSetMock).toHaveBeenCalledWith({ layoutSetIdToUpdate: 'pdfLayoutSetId' });
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
    expect(deleteDataTypeFromAppMetadataMock).not.toHaveBeenCalled();
  });

  it('should not call deleteLayoutSet when pdf-task is deleted and no layoutSet exists', () => {
    const taskMetadata = createTaskMetadataMock(
      'pdf',
      getMockBpmnElementForTask('pdf').businessObject,
    );

    const onProcessTaskRemoveHandler = createOnRemoveProcessTaskHandler({});

    onProcessTaskRemoveHandler.handleOnProcessTaskRemove(taskMetadata);
    expect(deleteLayoutSetMock).not.toHaveBeenCalled();
    expect(mutateApplicationPolicyMock).not.toHaveBeenCalled();
    expect(deleteDataTypeFromAppMetadataMock).not.toHaveBeenCalled();
  });
});
