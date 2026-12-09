# AGENTS.md

- Ask before you change the JSON of the callback state, a command's key or payload, or the shape of the steps a
  workflow is enqueued with. Workflows already in flight still carry what the previous version wrote, as
  [in-flight workflows](../../../../docs/workflow-engine-integration.md#in-flight-workflows) explains.
- When such a change is one a pod on the previous version cannot run or would drop, raise `WorkflowContract.Version`
  in the same change.
- Leave the stages of a built-in service task as they are, also with a raised version. A newer pod runs an older plan
  by position, and when it runs a step again after an older pod's response was lost, its pipeline's length decides
  whether a stage or the next process step follows. An appended stage would have both enqueued. Changing a built-in
  pipeline first needs each step to carry the pipeline it was planned with.
- `WorkflowContractTests` and `FiksArkivServiceTaskTest` fail on a change to the shapes they capture until you decide,
  and `WorkflowContractTests` compares the built-in pipelines with the snapshots of earlier versions. They do not
  capture which steps a transition plans or in what order, nor a change of meaning under the same shape, so decide
  those without them.
- Some types here and in `Features/Process` look redundant and are deliberate, such as the enums that come in pairs.
  Do not merge them in passing.
- Keep each step of a service task's pipeline the last step of its own workflow, with nothing before it but an
  external stage's `MintMailbox` step. Each step's completion enqueues the next workflow, so a step that shares a
  workflow with the next one runs that one twice.
- A primary workflow either starts with `AcquireProcessingStatus`, which claims the instance from `idle`, or is
  enqueued from a callback of the chain that holds the instance, with that callback's state. Never capture state
  from a read while the instance is `processing` and enqueue with it: its versions would let it run between a
  service task's stages. `WorkflowEngineService` refuses a chain start that does not claim first, and
  `WorkflowEnqueueRulesTests` lists the places that enqueue; check a new one against this rule before adding it.
- After you change the steps a transition plans, the callbacks or the service task relay, run the
  [integration tests](README.md).

## Mailboxes

A reply step names its external stage by index, like any step, so a pipeline reshaped while a workflow is in flight
can hand a reply to another stage's handler. We accept that hazard and leave it unguarded, as
[in-flight workflows](../../../../docs/workflow-engine-integration.md#in-flight-workflows) explains. Do not add a guard
for it in passing.
