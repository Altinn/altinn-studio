import type ElementRegistry from 'diagram-js/lib/core/ElementRegistry';
import type { TaskEvent } from '../../types/TaskEvent';
import type { BpmnBusinessObjectEditor } from '../../types/BpmnBusinessObjectEditor';
import { BpmnModelerInstance } from './BpmnModelerInstance';
import { TaskUtils } from '../taskUtils';

type TaskElement = TaskEvent['element'];
type TaskExtension = NonNullable<
  NonNullable<BpmnBusinessObjectEditor['extensionElements']>['values']
>[number];

const getSignatureDataType = (
  businessObject: TaskElement['businessObject'] | undefined,
): string | undefined =>
  TaskUtils.getTaskExtensionFromBusinessObject<TaskExtension>(businessObject)?.signatureConfig
    ?.signatureDataType;

/**
 * Returns a function that gives the task's id when it is called, or undefined once the task has been removed. A signing
 * task is found by its signature data type, which is generated for it, so it is found after a rename and after the
 * editor has been closed or opened again. While the editor is closed, the saved process is read.
 */
export function trackTaskId(
  task: TaskElement,
  getSavedBpmn: () => Promise<string>,
): () => Promise<string | undefined> {
  const signatureDataType = getSignatureDataType(task.businessObject);
  return async () => {
    const modeler = BpmnModelerInstance.getExistingInstance();
    if (!signatureDataType) {
      if (!modeler) return task.id;
      const elementRegistry: ElementRegistry = modeler.get('elementRegistry');
      return elementRegistry.get(task.id) === task ? task.id : undefined;
    }
    if (modeler) {
      const elementRegistry: ElementRegistry = modeler.get('elementRegistry');
      return elementRegistry.find(
        (element) => getSignatureDataType(element.businessObject) === signatureDataType,
      )?.id;
    }
    const savedBpmn = await getSavedBpmn().catch((): undefined => undefined);
    return savedBpmn === undefined
      ? task.id
      : findTaskIdBySignatureDataType(savedBpmn, signatureDataType);
  };
}

function findTaskIdBySignatureDataType(
  bpmnXml: string,
  signatureDataType: string,
): string | undefined {
  const document = new DOMParser().parseFromString(bpmnXml, 'application/xml');
  const match = Array.from(document.getElementsByTagNameNS('*', 'signatureDataType')).find(
    (element) => element.textContent?.trim() === signatureDataType,
  );
  let element = match?.parentElement;
  while (element && element.localName !== 'task') element = element.parentElement;
  return element?.getAttribute('id') ?? undefined;
}
