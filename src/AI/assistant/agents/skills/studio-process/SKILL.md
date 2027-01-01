---
name: studio-process
description: Change the app process in App/config/process/process.bpmn. Covers tasks and task types, service tasks such as PDF and eFormidling, exclusive gateways and their conditions, actions, and the files to update when you add, rename or remove a task.
---

The studio-app-development skill lists the files to change with a task ID.

## Tasks and flows

- Write `pdf`, `subformPdf`, `eFormidling`, `fiksArkiv` and your own `IServiceTask` as `<bpmn:serviceTask>`, and every
  other task type as `<bpmn:task>`.
- A task has exactly one outgoing flow. Only an `<bpmn:exclusiveGateway>` branches. The app does not support other BPMN
  elements, such as `parallelGateway` and `userTask`.
- A gateway lists all its outgoing flows in `<bpmn:outgoing>`. The app never follows a flow that is not listed.
- Keep `<bpmndi:BPMNDiagram>`, and give each new element a shape or an edge there. Studio draws the process from them.

## Gateways

This form works in v8 and v9: each flow has a condition, exactly one condition is true in every case, and the gateway
has no `default`.

```xml
<bpmn:exclusiveGateway id="Gateway_1">
  <bpmn:incoming>Flow_1</bpmn:incoming>
  <bpmn:outgoing>Flow_high</bpmn:outgoing>
  <bpmn:outgoing>Flow_low</bpmn:outgoing>
  <bpmn:extensionElements>
    <altinn:gatewayExtension>
      <altinn:connectedDataTypeId>model</altinn:connectedDataTypeId>
    </altinn:gatewayExtension>
  </bpmn:extensionElements>
</bpmn:exclusiveGateway>
<bpmn:sequenceFlow id="Flow_high" sourceRef="Gateway_1" targetRef="Task_2">
  <bpmn:conditionExpression>["greaterThan", ["dataModel", "amount"], 1000]</bpmn:conditionExpression>
</bpmn:sequenceFlow>
<bpmn:sequenceFlow id="Flow_low" sourceRef="Gateway_1" targetRef="EndEvent_1">
  <bpmn:conditionExpression>["not", ["greaterThan", ["dataModel", "amount"], 1000]]</bpmn:conditionExpression>
</bpmn:sequenceFlow>
```

- Use `not` for the other branch. When the field is empty, `greaterThan` and `lessThanEq` are both `false`, and the
  process stops.
- Set `connectedDataTypeId` when a condition reads the data model. After a PDF task the gateway has no data without it.
- `["gatewayAction"]` is `null` after a plain submit and after a PDF task. Route a rejection with
  `["equals", ["gatewayAction"], "reject"]` on one flow and `["notEquals", ["gatewayAction"], "reject"]` on the other.

## Actions

A button works only when the task lists its action and the policy permits it. Put this after `<altinn:taskType>`, with
`confirm` on a confirmation task, `sign` on a signing task, and the action of each `ActionButton` and `CustomButton`:

```xml
<altinn:actions>
  <altinn:action>confirm</altinn:action>
  <altinn:action type="serverAction">myServerAction</altinn:action>
</altinn:actions>
```

## PDF tasks

- The PDF goes in the data type `ref-data-as-pdf`, which allows `application/pdf`.
- `autoPdfTaskIds` prints the pages of the tasks it lists. v8 ignores `excludeFromPdf` there. For a PDF of a page of
  your own, remove `autoPdfTaskIds` and give the PDF task a UI folder with the form's data type, the page, and
  `"pages": { "order": [], "pdfLayoutName": "<page>" }` in `Settings.json`.
- In v8, `order` lists a page with a retry button, as on the docs page about PDF. If `order` is empty and the PDF fails,
  the user sees only a loader.
- Put the PDF task before a confirmation task that has no UI folder. Its standard page shows the PDF, but not the
  answers.
- When a PDF task starts again, such as after a rejection, Altinn deletes its old PDF. Write no code for this.

## Docs

- v8: [task types](https://docs.altinn.studio/nb/altinn-studio/v8/reference/process/tasks/),
  [service tasks](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/service-tasks/), which need
  `Altinn.App.Api` 8.9.0, [gateways](https://docs.altinn.studio/nb/altinn-studio/v8/reference/process/flowcontrol/),
  [PDF](https://docs.altinn.studio/nb/altinn-studio/v8/guides/development/pdf/)
- v9:
  [task types](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/task-types/),
  [service tasks](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/service-tasks/),
  [gateways](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/reference/configuration/process/flowcontrol/),
  [PDF](https://docs.altinn.studio/nb/altinn-studio/v9/develop-a-service/process/pdf/)
