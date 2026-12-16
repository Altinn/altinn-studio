# AGENTS.md

- Ask before you change the JSON of the callback state, a command's key or payload, or the shape of the steps a
  workflow is enqueued with. Workflows already in flight still carry what the previous version wrote, as
  [in-flight workflows](../../../../docs/workflow-engine-integration.md#in-flight-workflows) explains. In short:
  - Only add fields to the callback state and command payloads. Never remove or rename one. Mark a field a pod
    cannot do without `required`, and give a new field a default instead.
  - Keep `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]` on the state and payload types, and
    leave the Storage types they carry lenient.
  - Do not change the stages of a built-in service task. Add new behavior as a new command or service task.
  - Keep the callback token's actor, the signed envelope and the encryption format readable by the previous version.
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
