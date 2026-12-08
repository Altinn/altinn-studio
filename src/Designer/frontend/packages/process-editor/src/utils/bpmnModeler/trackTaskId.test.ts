import { afterEach, describe, expect, it, vi } from 'vitest';
import type BpmnModeler from 'bpmn-js/lib/Modeler';
import { trackTaskId } from './trackTaskId';
import { BpmnModelerInstance } from './BpmnModelerInstance';
import type { TaskEvent } from '../../types/TaskEvent';

const task = { id: 'Task_1' } as TaskEvent['element'];

const modelerWith = (registeredTask: unknown): BpmnModeler =>
  ({ get: () => ({ get: () => registeredTask }) }) as unknown as BpmnModeler;

const openEditor = (modeler: BpmnModeler | null): void => {
  vi.spyOn(BpmnModelerInstance, 'getExistingInstance').mockReturnValue(modeler);
};

describe('trackTaskId', () => {
  afterEach(() => vi.restoreAllMocks());

  it('returns the task id without creating a modeler when the editor is closed', () => {
    BpmnModelerInstance.destroyInstance();
    const getTaskId = trackTaskId(task);

    expect(getTaskId()).toBe('Task_1');
    expect(BpmnModelerInstance.getExistingInstance()).toBeNull();
  });

  it('returns the task id while the task is in the process', () => {
    openEditor(modelerWith(task));

    expect(trackTaskId(task)()).toBe('Task_1');
  });

  it('returns the renamed id after a rename', () => {
    const renamedTask = { id: 'Task_1' } as TaskEvent['element'];
    openEditor(modelerWith(renamedTask));
    const getTaskId = trackTaskId(renamedTask);
    renamedTask.id = 'RenamedTask';

    expect(getTaskId()).toBe('RenamedTask');
  });

  it('returns undefined when the task has been removed', () => {
    openEditor(modelerWith(undefined));

    expect(trackTaskId(task)()).toBeUndefined();
  });

  it('returns undefined when another task with the same id has replaced it', () => {
    openEditor(modelerWith({ id: 'Task_1' }));

    expect(trackTaskId(task)()).toBeUndefined();
  });

  it('finds the task by id when the editor has been opened again', () => {
    openEditor(modelerWith(task));
    const getTaskId = trackTaskId(task);
    vi.mocked(BpmnModelerInstance.getExistingInstance).mockReturnValue(
      modelerWith({ id: 'Task_1' }),
    );

    expect(getTaskId()).toBe('Task_1');
  });

  it('returns undefined when the editor has been opened again without the task', () => {
    openEditor(modelerWith(task));
    const getTaskId = trackTaskId(task);
    vi.mocked(BpmnModelerInstance.getExistingInstance).mockReturnValue(modelerWith(undefined));

    expect(getTaskId()).toBeUndefined();
  });
});
