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
 * editor has been closed or opened again. While the editor is closed, the saved process is read. A pasted task keeps
 * the signature data type of the task it was copied from, so when several tasks have it, none of them is chosen.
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
      if (elementRegistry.get(task.id) === task) return task.id;
      const matches = elementRegistry.filter(
        (element) => getSignatureDataType(element.businessObject) === signatureDataType,
      );
      return matches.length === 1 ? matches[0].id : undefined;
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
  const matches = Array.from(document.getElementsByTagNameNS('*', 'signatureDataType')).filter(
    (element) => element.textContent?.trim() === signatureDataType,
  );
  if (matches.length !== 1) return undefined;
  let element = matches[0].parentElement;
  while (element && element.localName !== 'task') element = element.parentElement;
  return element?.getAttribute('id') ?? undefined;
}
