import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import type { TaskEvent } from '../../types/TaskEvent';
import { BpmnModelerInstance } from './BpmnModelerInstance';

/**
 * The task's id now, which follows a rename, or undefined when the task has been removed. When the editor has closed,
 * the task's last id is returned, since closing does not remove it.
 */
export function getCurrentTaskId(task: TaskEvent['element']): string | undefined {
  const modeler = BpmnModelerInstance.getExistingInstance();
  if (!modeler) return task.id;
  const elementRegistry: ElementRegistry = modeler.get('elementRegistry');
  return elementRegistry.get(task.id) === task ? task.id : undefined;
}
