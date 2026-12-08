import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import type { TaskEvent } from '../../types/TaskEvent';
import { BpmnModelerInstance } from './BpmnModelerInstance';

/**
 * Returns a function that gives the task's id at the time it is called: it follows a rename, and it is undefined once
 * the task has been removed. While the editor is closed, the task's last id is returned, since closing does not remove
 * it. When the editor has been opened again, the task is found by its id in the saved process.
 */
export function trackTaskId(task: TaskEvent['element']): () => string | undefined {
  const modelerAtAdd = BpmnModelerInstance.getExistingInstance();
  return () => {
    const modeler = BpmnModelerInstance.getExistingInstance();
    if (!modeler) return task.id;
    const elementRegistry: ElementRegistry = modeler.get('elementRegistry');
    const element = elementRegistry.get(task.id);
    const isPresent = modeler === modelerAtAdd ? element === task : element !== undefined;
    return isPresent ? task.id : undefined;
  };
}
