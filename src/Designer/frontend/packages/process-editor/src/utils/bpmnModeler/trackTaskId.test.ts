import { afterEach, describe, expect, it, vi } from 'vitest';
import type BpmnModeler from 'bpmn-js/lib/Modeler';
import { trackTaskId } from './trackTaskId';
import { BpmnModelerInstance } from './BpmnModelerInstance';
import type { TaskEvent } from '../../types/TaskEvent';

type TaskElement = TaskEvent['element'];

const signingTask = (id: string, signatureDataType: string): TaskElement =>
  ({
    id,
    businessObject: {
      extensionElements: {
        values: [{ $type: 'altinn:TaskExtension', signatureConfig: { signatureDataType } }],
      },
    },
  }) as unknown as TaskElement;

const plainTask = { id: 'Task_1', businessObject: {} } as unknown as TaskElement;

const openEditorWith = (...elements: TaskElement[]): void => {
  const elementRegistry = {
    get: (id: string) => elements.find((element) => element.id === id),
    filter: (match: (element: TaskElement) => boolean) => elements.filter(match),
  };
  const modeler = { get: () => elementRegistry } as unknown as BpmnModeler;
  vi.spyOn(BpmnModelerInstance, 'getExistingInstance').mockReturnValue(modeler);
};

const closeEditor = (): void => {
  vi.spyOn(BpmnModelerInstance, 'getExistingInstance').mockReturnValue(null);
};

const savedBpmnWith = (taskId: string, signatureDataType: string) => (): Promise<string> =>
  Promise.resolve(`<?xml version="1.0" encoding="UTF-8"?>
<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process">
  <bpmn:process id="Process_1">
    <bpmn:task id="${taskId}">
      <bpmn:extensionElements>
        <altinn:taskExtension>
          <altinn:taskType>signing</altinn:taskType>
          <altinn:signatureConfig>
            <altinn:signatureDataType>${signatureDataType}</altinn:signatureDataType>
          </altinn:signatureConfig>
        </altinn:taskExtension>
      </bpmn:extensionElements>
    </bpmn:task>
  </bpmn:process>
</bpmn:definitions>`);

const noSavedBpmn = (): Promise<string> => Promise.reject(new Error('not expected'));

describe('trackTaskId', () => {
  afterEach(() => vi.restoreAllMocks());

  describe('for a signing task', () => {
    const task = signingTask('Task_1', 'signature-abc');

    it('returns the task id while the task is in the process', async () => {
      openEditorWith(task);

      expect(await trackTaskId(task, noSavedBpmn)()).toBe('Task_1');
    });

    it('returns the new id after a rename, also in an editor opened again', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, noSavedBpmn);
      openEditorWith(signingTask('RenamedTask', 'signature-abc'));

      expect(await getTaskId()).toBe('RenamedTask');
    });

    it('returns undefined when the task has been removed', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, noSavedBpmn);
      openEditorWith();

      expect(await getTaskId()).toBeUndefined();
    });

    it('returns undefined when another task with the same id has replaced it', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, noSavedBpmn);
      openEditorWith(signingTask('Task_1', 'signature-other'));

      expect(await getTaskId()).toBeUndefined();
    });

    it('returns its own id when a copy of it is in the process', async () => {
      const copy = signingTask('Task_2', 'signature-abc');
      openEditorWith(task, copy);

      expect(await trackTaskId(task, noSavedBpmn)()).toBe('Task_1');
      expect(await trackTaskId(copy, noSavedBpmn)()).toBe('Task_2');
    });

    it('returns undefined when it cannot tell the task from a copy', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, noSavedBpmn);
      openEditorWith(
        signingTask('Task_1', 'signature-abc'),
        signingTask('Task_2', 'signature-abc'),
      );

      expect(await getTaskId()).toBeUndefined();
    });

    it('reads the saved process while the editor is closed', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, savedBpmnWith('RenamedTask', 'signature-abc'));
      closeEditor();

      expect(await getTaskId()).toBe('RenamedTask');
    });

    it('returns undefined when the saved process no longer has the task', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, savedBpmnWith('Task_1', 'signature-other'));
      closeEditor();

      expect(await getTaskId()).toBeUndefined();
    });

    it('returns the last id when the saved process cannot be read', async () => {
      openEditorWith(task);
      const getTaskId = trackTaskId(task, noSavedBpmn);
      closeEditor();

      expect(await getTaskId()).toBe('Task_1');
    });
  });

  describe('for a task without a signature data type', () => {
    it('returns the task id while the same task is in the process', async () => {
      openEditorWith(plainTask);

      expect(await trackTaskId(plainTask, noSavedBpmn)()).toBe('Task_1');
    });

    it('returns undefined when the task has been removed', async () => {
      openEditorWith();

      expect(await trackTaskId(plainTask, noSavedBpmn)()).toBeUndefined();
    });

    it('returns the task id without creating a modeler when the editor is closed', async () => {
      BpmnModelerInstance.destroyInstance();

      expect(await trackTaskId(plainTask, noSavedBpmn)()).toBe('Task_1');
      expect(BpmnModelerInstance.getExistingInstance()).toBeNull();
    });
  });
});
