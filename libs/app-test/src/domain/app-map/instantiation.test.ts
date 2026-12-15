import { describe, expect, it } from 'vitest';

import { firstTaskIn, formDataAtInstantiation, xmlRootsIn } from './instantiation.ts';

const process = `<?xml version="1.0"?>
<bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL">
  <bpmn:process id="Process_1">
    <bpmn:startEvent id="StartEvent_1"><bpmn:outgoing>Flow_start</bpmn:outgoing></bpmn:startEvent>
    <bpmn:task id="Task_2" />
    <bpmn:task id="Task_1" />
    <bpmn:sequenceFlow id="Flow_other" sourceRef="Task_1" targetRef="Task_2" />
    <bpmn:sequenceFlow id="Flow_start" sourceRef="StartEvent_1" targetRef="Task_1" />
  </bpmn:process>
</bpmn:definitions>`;

describe('form data at instantiation', () => {
  it('finds the task the start event leads to', () => {
    expect(firstTaskIn(process)).toBe('Task_1');
    expect(firstTaskIn('<definitions />')).toBeUndefined();
  });

  it('reads the XML root of each model class', () => {
    expect(
      xmlRootsIn([
        '[XmlRoot(ElementName="A3_RA0040_M")]\npublic class A3_RA0040_M {}',
        '[XmlRoot(ElementName = "melding", Namespace = "urn:x")]\n[Serializable]\npublic partial class Melding {}',
        '[XmlRoot("Skjema")]\npublic class Model {}',
      ]),
    ).toEqual({
      A3_RA0040_M: { name: 'A3_RA0040_M' },
      Melding: { name: 'melding', namespace: 'urn:x' },
      Model: { name: 'Skjema' },
    });
  });

  it('sends empty form data for the data types of the first task that the app does not create', () => {
    const metadata = {
      id: 'ssb/ra0040',
      dataTypes: [
        { id: 'ref-data-as-pdf' },
        {
          id: 'A3',
          taskId: 'Task_1',
          appLogic: { classRef: 'Altinn.App.Models.Melding', autoCreate: false },
        },
        {
          id: 'created',
          taskId: 'Task_1',
          appLogic: { classRef: 'Altinn.App.Models.Other', autoCreate: true },
        },
        {
          id: 'later',
          taskId: 'Task_2',
          appLogic: { classRef: 'Altinn.App.Models.Later', autoCreate: false },
        },
      ],
    };
    expect(
      formDataAtInstantiation(metadata, 'Task_1', {
        Melding: { name: 'melding', namespace: 'urn:x' },
      }),
    ).toEqual([
      { dataType: 'A3', xml: '<?xml version="1.0" encoding="utf-8"?>\n<melding xmlns="urn:x" />' },
    ]);
    expect(formDataAtInstantiation(metadata, undefined, {})).toEqual([]);
  });
});
