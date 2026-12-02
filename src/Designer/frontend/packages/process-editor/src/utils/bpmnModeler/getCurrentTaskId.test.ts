import { afterEach, describe, expect, it, vi } from 'vitest';
import type BpmnModeler from 'bpmn-js/lib/Modeler';
import { getCurrentTaskId } from './getCurrentTaskId';
import { BpmnModelerInstance } from './BpmnModelerInstance';
import type { TaskEvent } from '../../types/TaskEvent';

const task = { id: 'Task_1' } as TaskEvent['element'];

const mockModelerWith = (registeredTask: unknown): void => {
  const modeler = { get: () => ({ get: () => registeredTask }) } as unknown as BpmnModeler;
  vi.spyOn(BpmnModelerInstance, 'getExistingInstance').mockReturnValue(modeler);
};

describe('getCurrentTaskId', () => {
  afterEach(() => vi.restoreAllMocks());

  it('returns the task id without creating a modeler when the editor is closed', () => {
    BpmnModelerInstance.destroyInstance();

    expect(getCurrentTaskId(task)).toBe('Task_1');
    expect(BpmnModelerInstance.getExistingInstance()).toBeNull();
  });

  it('returns the task id while the task is in the process', () => {
    mockModelerWith(task);

    expect(getCurrentTaskId(task)).toBe('Task_1');
  });

  it('returns undefined when the task has been removed', () => {
    mockModelerWith(undefined);

    expect(getCurrentTaskId(task)).toBeUndefined();
  });
});
