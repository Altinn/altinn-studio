# Workflow engine integration

An app runs every process transition as workflows in the [workflow engine](../../../Runtime/workflow-engine/README.md),
which the [Workflow Engine App](../../../Runtime/workflow-engine-app/README.md) hosts. This doc covers the guarantees
the [integration code](../src/Altinn.App.Core/Internal/WorkflowEngine/README.md) depends on. The
[service task authoring guide](service-task-pipelines.md) covers the app developer's side, and the engine's
[technical guide](../../../Runtime/workflow-engine/docs/technical-guide.md) the engine's side.

## Workflows and steps

The app enqueues workflows in its own engine namespace, `{org}/{app}`, with one collection per instance. Every step
runs the engine's `app` command, which calls the app's callback endpoint once for the step. The callback runs the app
command that the step's command key names, such as `StartTask`.

A `process/next` request authorizes the action, runs its handler, validates the task, runs the gateways and prepares
the transition. It then enqueues an acquire workflow with a single `AcquireProcessingStatus` step. That step claims the
instance, and its callback enqueues the transition's primary workflow before it returns, so the collection cannot
settle between the two. Instantiation runs as one workflow that starts with the acquire step.

[`WorkflowStepSet`](../src/Altinn.App.Core/Internal/WorkflowEngine/WorkflowStepSet.cs) decides the steps, on
these rules:

- `CommitProcessState` is the commit boundary. It runs after the task-end or abandon steps and before the task-start
  steps, so each group runs while Storage holds the task it belongs to. Storage checks a data type's `taskIds` against
  the stored current task, with no exception for a process transition, so a task-end step can write the leaving task's
  data and a task-start step the entering task's, and neither can write data bound to another task.
- The process-end steps run after the commit, with no current task. `DeleteDataOnProcessEnd` deletes data, which
  Storage allows because the process has ended and the data type sets `autoDeleteOnProcessEnd`.
  `ConfirmCompleteOnProcessEnd` confirms the instance, which writes no data.
- `CleanupGeneratedFromTask` runs before the task-start hooks, so they never see data that an earlier visit to the
  task generated.
- A process hook gets a step only when one of the app's handlers runs for the task, or for the process end, so a
  transition carries no steps that have nothing to run. When more than one runs for it, the one step runs them in
  registration order under its step ID and saves once, after the last. If a handler fails, the step stops and the
  error names that handler, unless it read a missing or replaced element: the callback then reports the read, as
  [Callbacks](#callbacks) explains. A retry runs all of them again. The `StepOptions` of the first handler that
  declares any apply to the step, so to all of them together, and what the others declare is ignored.
  The app refuses to start when a handler class is registered twice by type for the same hook, since the step
  would run it twice.
- `StartTask`, `EndTask` and `AbandonTask` each run one stage of the task type's lifecycle pipeline
  (`IProcessTask.DefineStart`, `DefineEnd` and `DefineAbandon`), as `StartTask: 0`, `StartTask: 1`, …, so a failed
  stage retries without the ones before it. The default composes no stages, so a task type with nothing to do at a
  phase, as the built-in `data` task at every phase, gets no step. Each stage step carries its method's name as the `stepName` label, for the people
  following the task in Studio's admin panel; see [Step names](service-task-pipelines.md#step-names).
  A stage is named by position, like a service task item, so [in-flight workflows](#in-flight-workflows) applies.
- A service task runs each item of its pipeline as the last step of a workflow of its own. The first item runs in the
  transition's workflow after the commit, and each item's step enqueues the next item's workflow before its own
  settles, so the collection has an active head until the task ends. Any step can end the task, and the last item's
  completion does. The step that ends the task enqueues the next transition as a dependent workflow, which does not
  acquire the instance again.

## Callbacks

A callback checks the token and verifies the signed state for the instance. A unit-of-work command can stage
changes to the instance. The callback saves them in one Storage request and returns the re-signed state.

A snapshot command runs from verified state without contacting Storage, even on retry. It can change only the
workflow bookkeeping. `MintMailbox` adds the [mailbox](#mailboxes) to the state, and the callback signs it again
with the original instance, versions and form data. When the bookkeeping is unchanged, the callback returns the
incoming state byte for byte. The step that enqueues [auxiliary workflows](#auxiliary-workflows) and every step
in those workflows rely on this path because the instance may have moved on or been deleted.

| Response                | Meaning                                                                                          |
| ----------------------- | ------------------------------------------------------------------------------------------------ |
| 200                     | The step succeeded. The engine passes the returned state to the next step.                       |
| 200 with a `defer` part | The step waits. The engine parks the workflow and runs the step again later.                     |
| 401                     | The callback token is missing, invalid or expired, or does not cover the instance or command.    |
| 409                     | A handler reported a version conflict from a separate unit of work.                              |
| 422                     | A permanent failure, such as invalid state, a stale save or a stale read with no save to follow. |
| 500                     | A retryable failure, including an exception that a command throws.                               |

- A pod that cannot read the callback, such as one with no command for the key, defers the step, as
  [in-flight workflows](#in-flight-workflows) explains.
- The 422 answers set `nonRetryable: true` in their problem details. The engine fails the step on a 4xx other
  than 408, 418 and 429, but retries a 404 without the marker, since that means no route matched: a pod on an app
  version without callbacks, during a rolling deploy or after a rollback. After a rollback to such a version, deploying
  one with callbacks within the step's retry budget, a day by default, lets the workflow continue. A wrong callback URL
  is retried for that budget too, where it used to fail at once.
- Every command is idempotent, because the engine retries steps.
- An exception escaping a command normally gives the engine a retryable 500. If the callback's unit of work reports a
  missing or replaced element, the callback first [looks up the committed save](#saving-to-storage).
- Unit-of-work commands and app hooks leave the write to the callback. While the instance is processing, Storage rejects
  data and process writes that do not come from the workflow's own save.
- A deferral saves nothing and returns the incoming state, so the next attempt starts where this one did. A deferring
  step that changed data fails with a 422.

## Payment confirmation

A Nets notification can finish a paid task after the payer closes the form. To enable automatic confirmation, grant
the service owner (the app's `urn:altinn:org`) the `confirm` action on that payment task in `policy.xml`. The app
checks the payment ID and provider status, saves the payment and calls `process/next` as the service owner
([`PaymentService.HandlePaymentCompletedWebhook`](../src/Altinn.App.Core/Features/Payment/Services/PaymentService.cs)).
Only the task visit that created the checkout can be confirmed automatically. An older checkout without a stored
visit number can still be paid and confirmed by the payer.
A 403 leaves the payment recorded for the payer to confirm. The app logs the refusal and acknowledges the notification.

The call includes `If-Instance-Version-Match` with the version after saving payment. A mismatched version returns 412
before running an action. The action's own writes may advance that version. An intervening write by another
request causes a conflict instead of letting the action continue on the newer data. During a rolling deployment
an older pod can ignore the header. Signing writes to Storage outside the action's save, so the header cannot fence
it, and `process/next` answers a sign action that sends it with a 409.
[`ProcessController.NextElement`](../src/Altinn.App.Api/Controllers/ProcessController.cs) reads the header.

## Processing status

A transition holds the instance in `processing` from its first save to its last.

`AcquireProcessingStatus` moves the instance from `idle` to `processing` with a compare-and-set in Storage, against the
versions the request read. If going back from a payment task changes the checkout status, the app saves that change
against the version the gateway read and claims the resulting version. The claim runs in its own workflow
so that a request that crashes cannot leave the instance in `processing`. It stamps the transition's event times with
the step's execution reference time, which stays the same across retries.

- Acquired: the callback enqueues the primary workflow.
- Superseded: the instance changed, or another transition holds it. The step succeeds and enqueues nothing, because a
  failed acquire workflow would condemn the workflows queued behind it.
- Rejected: an invalid payload, or a lost claim during instantiation, fails permanently.

Every later save expects `processing`. `ReleaseProcessingStatus` moves the instance back to `idle` in the last save,
unless a service task follows. Then the workflow that the service task enqueues when it ends releases it. A
failed service task therefore leaves the instance in `processing`, and a resume runs the failed step without
acquiring.

## Saving to Storage

Unit-of-work commands save through Storage's aggregate mutation endpoint, with the step ID as the `Idempotency-Key`.
Storage replays a save with the same key and previous instance version without comparing the body, since a retry can
produce different bytes. On replay the callback discards its staged changes and uses the instance and versions
returned with the committed save. A separate instance read could pick up a later write.

The engine sets `earlierAttemptUnsettled` when a previous attempt failed, timed out or was interrupted. That
attempt may have committed before the engine lost contact. The flag stays set across deferrals. Without it,
the callback skips the initial lookup.

For a flagged unit-of-work command, the callback asks Storage for a save matching the step ID and the versions it would
send on a write. On a match, the callback uses the committed result without running the handler or saving
again. If there is no match, including when Storage returns 412 because the instance has advanced, the command
runs. A read-only step can finish, and Storage checks the versions again on any write. Other lookup failures
are retryable.

A worker that loses its lease may still have a callback in progress. If the retry checks Storage before the
first attempt commits, both attempts can run the handler. Use the step ID as the idempotency key for external
calls to avoid repeating their effects.

A service task stage, send, reply or timeout handler can reach a different decision each time it runs. The callback
saves each successful result as `callerResult` in the same mutation as any data changes. It also saves the result
when no data changed. On replay, Storage returns the first committed result. The callback uses that result to
choose the next step and decide whether to close the mailbox.
[ServiceTaskVerdictFormat](../src/Altinn.App.Core/Internal/WorkflowEngine/ServiceTaskVerdict.cs)
defines the stored format.

- An attempt that fails or defers before saving can still fail the step or make it wait even if another attempt
  commits. A later retry that finds the committed result follows it.
- If Storage returns a committed save without a result, the step fails permanently. An older app may have saved
  without one, or Storage may need an upgrade. An unreadable result is retryable because the next attempt may
  reach a newer app version that understands it.

Other commands skip the save when they have no changes.

The state carries the instance's data models unless `AppSettings.CacheFormDataInWorkflowState` is off. When not set, it
is on only in development, where the engine's dashboard can then show what each step did to the data models. Staging
environments such as TT02 leave them out, as production does. Without them, a callback reads each data model it needs
from Storage, which keeps the data models out of the engine's database. A data model without a blob version stays in
the state, since without a version to read by, a step that runs again after its save was committed would read what
that save wrote without noticing.

When a callback reads a file or an uncached model, it asks Storage for the current content with the captured
blob version as a precondition, if present. If Storage cannot find the content (404) or the version no longer
matches (412), the callback discards this attempt's changes and result, even if the handler caught the exception.
It looks up the step's save before responding.

- If Storage returns a matching save, the callback follows it.
- If there is no matching save, including when the instance has advanced beyond it, the original read determines
  the outcome. A version mismatch fails permanently with 422. A missing element fails retryably with 500 because
  Storage also returns 404 when the element still exists but its blob is unavailable.
- If the lookup itself fails, the engine retries. A 403 includes the service-owner diagnosis.

The callback logs the lookup outcome and the handler exception's type and stack trace, even if the command returned
the exception in a failure result or the lookup threw. Exception messages can contain Storage response bodies, so
the callback omits them.

While the instance is processing, only workflow saves can replace data elements. When capturing state, the callback
fetches only uncached forms that have no blob version. The next step can read versioned forms on demand.
After release, users can edit or delete forms again and no remaining step needs them, so capture reads none.

Storage retains a save's idempotency record for 48 hours by default. Retention must cover the period in which
a step can be retried or resumed. See [known gaps](#known-gaps) for what happens after expiry.

- Storage allows standalone data value patches and read status updates while the instance is processing, without
  changing its versions. A patch changes only the keys it sends, so writers that need more than last-writer-wins own
  separate keys. Values that other systems set, such as `dialog.id`, reach the callback state with the next save.
- With `autoDeleteOnProcessEnd`, the release save also hard-deletes the instance. Storage accepts that only together
  with the ended state and the move to `idle`.
- With `onProcessEnd.confirm`, a step after the process has ended confirms the instance as complete for the service
  owner, so Storage checks the `complete` grant against the end event. It runs before the release, because Storage
  refuses a confirmation in the save that hard-deletes the instance. The confirmation matters with
  `autoDeleteOnProcessEnd` too: Storage's cleanup removes a hard-deleted instance whose process has ended only once
  the instance carries a confirmation. A confirmation that Storage refuses, for example because the policy lacks the
  grant at the end event, fails the callback, and the engine retries the step. Once it gives up, the ended instance
  stays `processing` until the grant is fixed and an operator resumes the workflow, since `process/resume` refuses an
  ended process. See [known gaps](#known-gaps).

Callbacks save as the service owner, acting on the request's check of the user's right. An app's policy must give the
service owner the rights that the [policy analyzer](../src/Altinn.App.Analyzers/Authorization/ServiceOwnerActions.cs)
lists. Storage always lets the app owner commit a process transition.

A 403 on a callback's save, or on a call a command makes as the service owner, usually means the policy lacks one of
those rights, and the callback logs which policy to check. A 403 from a platform call that an app's own handler makes
can have another cause, so check which call was denied before changing the policy.

Storage also returns 403 when Altinn Authorization cannot reach a decision. The callback normally returns 500
on a denied save or lookup so the engine can retry. Its
[default retry strategy](../../../Runtime/workflow-engine-app/src/WorkflowEngine.App/appsettings.json) stops on a 403.

One exception applies when the app saves a service task result with a custom token. Only the organization that
owns the instance may store the result. The callback treats any 403 on that save as permanent and returns 422.

The gateways also run as the service owner, through the data accessor they are given. A gateway that calls
`IDataClient` directly acts as the caller, and the accessor does not see what it changes.

## Identity and idempotency

- The acquire workflow is keyed on the instance version alone, not the action or target. Two different transitions
  from the same version collide, and a repeated identical request joins the first.
- The engine leaves the workflow context, the state and the labels of workflows and steps out of its idempotency
  hash. Requests that differ only in actor or language share the acquire workflow, and the first request's language
  applies to the whole chain.
- A callback uses its step ID as the key for its save and for any successor enqueue. Each step enqueues at most
  once, including the step that submits an entire auxiliary batch. A missing or empty step ID fails the callback
  before the command runs.
- A retry with different signed state joins the first enqueue and keeps its original state. If the request fingerprint
  changes, the engine returns 409. The service task relay accepts an existing non-abandoned workflow under the step ID.
  For a process transition, the app also checks that exactly one candidate matches the source task visit and that it
  depends on the same parent.

## Concurrent requests

`process/next` does not check earlier workflows before it enqueues, because the instance can move between the check
and the enqueue. Its own workflow's outcome answers it. Each answer below is a 409 with that `processNextState`:

- While the instance is processing, `retrying` while the transition runs, or `resumeRequired` once it has failed.
- From the same version with the same transition, such as a double click, the request joins the first workflow. With a
  different transition it gets `concurrentTransition` at once.
- Queued behind a terminally failed workflow, the request is condemned and answers `resumeRequired`. A resume with
  cascade revives it, and its compare-and-set decides whether it moves the process.
- With a superseded acquire, the request answers `instanceChanged` when the task and its flow number are unchanged.
  The flow number rises on every task entry, so a gateway back to the same task counts as moving on. If a later request
  moved the process meanwhile, the caller sees that move as its result.

An enqueue that gets no answer from the engine fails without knowing whether the workflow exists. A retry from the
same version reuses the key and joins the workflow if it exists.

## Callback state and authentication

The engine stores the callback state and passes it to each callback, so a callback never reads the process from
Storage. The app signs the state with an HMAC.

With `AppSettings.EncryptWorkflowEngineData` on, the app also encrypts the state, each step's command payload and
each message it forwards into a mailbox with AES-GCM, under a key derived from the same app code. When not set, it is
off in development, such as localtest, and on in every other environment, TT02 included, so TT02 runs what production
runs. An environment whose name the app does not recognize encrypts too. The engine's database and dashboard then show
none of them in readable form. What the engine reads stays readable: the request context, labels, defer reasons and
error details. The request context holds the callback token, which carries the acting user, so a person's national
identity number stays readable there. A forwarded message counts against the engine's mailbox size limit encrypted,
which makes it about a third larger.

The same plaintext encrypts to the same value under the same app code, so a retried enqueue still matches the
fingerprint the engine stored for its idempotency key. A retry that crosses the app's switch to a new code, which the
paragraph on rotation below describes, or a deploy that changes the setting, sends different bytes, and the engine
refuses it as a conflict. For a user request, reloading shows the transition that already started. Callback
enqueues follow the [conflict rules](#identity-and-idempotency) above.

Only writing follows the setting. The app recognizes an encrypted value by its `enc.v1.` prefix and reads plain ones
too, so turning it on or off does not break workflows in flight. A plain value that already starts with `enc.v1.` is
encrypted even with the setting off, so it reads back unchanged. An encrypted command payload is bound to its instance
and command key, not to one step, and a forwarded message to its delivery, so neither decrypts on another instance or
delivery. Because plain values are still read, encryption keeps the data confidential across instances but does not
show that it is intact. This protects data at rest in the engine, not from someone in the cluster, since app pods can
read Storage.

A callback token, signed with a `WorkflowEngineCallback` app code from the
[operator](../../../Runtime/operator/README.md), names the instance, the actor and the commands of the workflows in
the enqueue. The engine stores the token without reading it and replays it on every callback, so the actor reaches the
callback as the app minted it. A callback runs as `Authenticated.App`, whose `OnBehalfOf` is the client the actor
names, and the profile lookups for a user go through the service owner. An organization authenticated without being a
service owner cannot start a transition: the app refuses it with a 403 when it builds the actor.

The state has its own signature, so a leaked token cannot be combined with forged state. The token for auxiliary
workflows lists the commands in a step payload that the engine stores unsigned, so an engine that changed the payload
could widen that list. The token stays bound to its actor and instance.

The operator rotates the codes, and the app's pods read the rotated secret at different times. A callback can land on
any pod, so a pod accepts every code it has read but signs and encrypts with a new code only an hour after the operator
issued it ([`AppCodeRotation`](../src/Altinn.App.Core/Infrastructure/Clients/Secrets/AppCodeRotation.cs)). By then
every pod has read it. A pod that signed with it at once would have its tokens and state rejected by pods that had
not, and the engine fails a workflow on that 4xx. Each pod measures the hour with its own clock, so the pods switch
within the clock skew between them, and only a retry that falls in that skew or crosses the switch encrypts with a
different code. The notification and payment callback codes follow the same rule.

Neither the token nor the state of a waiting workflow is refreshed, and both expire with the app code that signed
them. A workflow still waiting then fails with a permanent 401, and so does a resume. Nothing checks this per
workflow. Instead the engine's caps on wait budgets and mailbox timeouts stay well inside how long the operator keeps
a code valid, less the hour a pod waits before it signs with a new code, as
[`EngineSettings`](../../../Runtime/workflow-engine/src/WorkflowEngine.Models/EngineSettings.cs) describes.

The actor carries the request's language, so hooks, service tasks and the PDFs they render follow what the user chose.

## Auxiliary workflows

Event registrations and the instantiation notification run as auxiliary workflows beside the process, one per
command. The engine's technical guide defines
[primary and auxiliary workflows](../../../Runtime/workflow-engine/docs/technical-guide.md#primary-and-auxiliary-workflows),
and the [ADR](../../../../docs/adr/2026-07-10-workflow-engine-noncritical-side-effects.md) records why.

- They are enqueued in one atomic batch: right after the task-start steps for a task transition, and after the
  release for a process end, so `completed` is announced only for a finished process.
- They exist only once the transition has committed and its task has started; a failure before that schedules nothing
  until a resume gets past it. They carry their own state, and run independently of the primary workflow. The
  `process/next` wait, the next transition and status reads ignore them.
- Nothing orders them. The Events component delivers at least once and in any order anyway, so consumers that mirror
  process state from Altinn events must handle that. An auxiliary command that must run after another needs an
  explicit dependency.

## Waiting and failures

A request that enqueues a transition waits until its chain settles, and then reads the instance from Storage. The
chain is the workflow it enqueued and every later primary workflow. The wait follows the collection's
[event stream](../../../Runtime/workflow-engine/docs/technical-guide.md#collection-events) until the collection has
settled, and never polls. When every head in a snapshot has completed, the transition has succeeded, and the wait
reads only the instance. That holds because every workflow that carries a transition on is enqueued from inside a
step of the one before it, before that step settles, so a chain never shows every head completed while work
remains. An enqueue from outside a step would break it. When every head is terminal but one did not complete, the
wait lists the chain to report the failure. A chain that the list shows active again, after a resume for example,
keeps the wait going.

- The wait answers 504 after a fixed time.
- When every active workflow in the chain is parked, on a deferring service task or as a receive workflow, the wait
  returns on the first snapshot that shows it. The transition has committed by then, and the task goes on without the
  request: process/next and process/resume answer 202 with the process state, and instantiation answers 201 as usual.
  The heads alone cannot show this, since a receive workflow heads the chain from its enqueue while the segment
  before it still runs, so the wait lists the chain when a head is parked.
- The server logs the detail of a failure. Clients get a generic message and the kind of failure.
- The engine deploys ahead of released apps, so it can report a status or role that this version does not know. The
  app counts a workflow with an unknown status as still running, and the process waits on a workflow with an unknown
  role. Neither a workflow nor a step with an unknown status counts as failed or completed. The app waits on a
  workflow's own status, the engine's verdict on its steps, so an unknown step status alone does not hold the wait.
  The app logs each unknown value once.

When the stream is refused, cannot be opened, breaks, ends before the wait is decided or stays silent for longer
than a few missed sweeps, the wait opens it again, all within the same time limit. When the stream falls silent a
second time, the wait answers 504 at once: a new stream gets past a hung replica or connection, but when the database
fails every replica goes silent, and the old stream would have resumed as well.
[`CollectionEventFollower`](../src/Altinn.App.Core/Internal/WorkflowEngine/Http/CollectionEventFollower.cs) holds the
silence limit and the delays.

- Every failure is retried, including a 404, since during a rolling engine deploy the next attempt can reach a
  replica that serves the stream. A refused attempt costs the engine no database work.
- The delay before the next attempt doubles up to a cap, and a random part of up to half is taken off, so that waits
  refused together do not come back together. It starts over when a stream breaks or goes silent after a snapshot,
  as when its engine replica is lost. A stream the engine ended keeps the delays growing: the engine ends a settled
  stream again at once for as long as the list shows the chain active, and the wait cannot tell that end from a
  replica that stops in an orderly way.
- A wait with failed attempts logs one line with their number and the last failure: as information when the wait was
  still decided, and as a warning when it ran out of time. A stream the engine ended is not a failed attempt. Each
  failed attempt is logged at debug.

Reads report the current task's transition: idle, processing or failed, the target task, and for a failure its kind
and the workflow ID as a support reference. A deferred step also reports the task's reason for waiting. A read fails
with a 500 when the engine does not answer within a few seconds, since an app cannot work without it.

## Creating an instance

When the workflow that creates an instance fails, the request usually answers within about a minute and deletes the
instance, so that the caller can create it again, as in v8.

- Each step of that workflow is retried for at most 30 seconds, and an attempt is cut off after 20 seconds. A step
  that asks for less keeps its own limits. A step that keeps failing or hangs therefore usually fails the workflow
  while the request waits, and the answer names the step and its last error. If the steps together take longer than
  the request waits, the answer is a timeout that names no step, and the instance is kept. A service task that is the
  first task keeps its own retries, since it may take longer.
- When the workflow the request enqueued failed before the instance was created, the request releases the instance as
  the service owner, at the versions read once the workflow failed, and then deletes it as the caller. Storage deletes
  only an `idle` instance. The caller needs the `delete` right, which the default policy gives end users but not the
  service owner.
- The instance counts as created, and is kept for a resume, once the failed step is the enqueue of the auxiliary
  workflows or the release, since the events and the notification may have gone out. So it is when the first task is a
  service task that has started, when a later workflow of the chain failed, when the instance is no longer held or has
  changed since the workflow failed, and when the wait ran out while the workflow still runs. A caller without the
  `delete` right, or a rights check that fails, keeps it too.

## Recovering from failures

Every failure after the acquire step stays resumable, except the creation of an instance that the request deleted, or
released without confirming that it was deleted. The app never abandons a workflow. If an operator abandoned the
newest one, the request reports that the action never ran. The engine deletes terminal workflows after its retention
period, which bounds how long a resume is possible.

- A failed primary workflow leaves the instance stuck until someone calls `process/resume`. It resumes the failed
  workflow with cascade, so the condemned workflows run too, and waits like `process/next`. The frontend offers the
  user a retry when a service task failed. Other failures show the support reference, and an operator resumes them.
  `process/resume` refuses an ended process, so a failure in the process-end steps is resumed with the engine's resume
  API instead. See [known gaps](#known-gaps).
- A failed auxiliary workflow means lost events or a lost notification. Only the engine's
  [failure alert](../../../Runtime/workflow-engine/docs/technical-guide.md#alerting-on-terminal-failures) shows it,
  with `is_head="false"`. An operator resumes it with the engine's resume API, which is always valid since it carries
  its own state. `process/resume` never targets it. A failure in the process-end steps holds back that transition's
  auxiliary workflows until a resume.

## Service tasks without workflow

v8 ran a service task in the request that entered it. When the task failed, it left the instance idle in the task and
ran the task again on the next `process/next`. v9 keeps the instance processing through a service task, so an idle
instance in a service task, with no workflow running or failed, comes from v8: a service task without workflow.

- Reads report the task as failed, with the task as target and no failure, so the frontend offers its retry.
- `process/next` and `process/resume` start the task again, as a transition from the task to a new visit of it that
  starts the task without ending it. It runs as any transition into a service task: the task-start hooks and stages
  run a second time, `CleanupGeneratedFromTask` replaces what an earlier run generated, and the process goes on after
  the task.
- As in v8, `process/next` with a reject the BPMN allows from the task abandons it without running it, and any other
  action than `write` or the task type is refused with a 409.

## Mailboxes

A mailbox lets a service task wait for a message instead of polling. App developers know it as an external stage's
reply address. The [authoring guide](service-task-pipelines.md#external-stages-work-answered-by-a-message) covers how
a task uses one, and the engine's
[technical guide](../../../Runtime/workflow-engine/docs/technical-guide.md#mailboxes) how the engine stores and
delivers messages.

- An external stage is one pipeline item. A `MintMailbox` step creates its mailbox right before the send, keyed on its
  own step ID, so a retried send runs against the address it already published. The mailbox travels in the callback
  state, keyed by the stage's index, because no later step can derive the mint's key. On retry, the same step ID
  returns the original address and deadline.
- The send shares its workflow only with the `MintMailbox` step before it. Each reply runs alone in a receive workflow
  parked on the mailbox, because the engine hands a message only to a workflow's first step. A reply step carries the
  same item index as the send, and the mailbox receipt in its callback tells the two apart. Every other item after
  the first runs in a continuation workflow.
- A service task keeps at most one mailbox open: an external stage closes its mailbox before the next item starts.
- Reads and new requests see the task as running while a stage waits for replies, since the collection keeps an
  active head (see [Workflows and steps](#workflows-and-steps)). One resume with cascade revives a failed chain.
- Only the step that is done with the replies, or that ends the task, closes the mailbox, and it does so before it
  starts anything that follows. A failure closes nothing, so a resume runs the failed step against the same
  mailbox.
- Each hop re-signs with the current app code. If the code that sealed a message expires before the handler
  can read it, the step fails permanently. A retry that finds a committed result checks the mailbox against
  the signed state and continues without reopening the message.
- `IServiceTaskReplyForwarder` seals a message in an envelope signed for the mailbox, the service task type and the
  idempotency key, so someone with access to the engine API cannot redirect or replay it. The forwarder does not check
  the mailbox's status first. The engine answers a key it already holds with 200 even after the mailbox closed, so a
  check would dead-letter a message that still waits to be read.
- Integration tests match the operation IDs of receive and continuation workflows.

## In-flight workflows

A workflow runs its later steps on whatever app version is running then, with the callback token, callback state,
command keys, payloads and step lists that the enqueueing version wrote. During a rolling deploy a step can reach a pod
on either version, and after a rollback the older one.

A pod that cannot read a callback defers the step, so the engine runs it again until a pod that can read it answers.
It cannot read a command key it has no command for, a service task type it has no service task for, or callback state
or a command payload with a field it does not know, without a field it needs, or that is not JSON. The pod hands the
state back as it came.

- The first deferral waits 5 seconds, and each next one twice as long, up to 5 minutes.
- A deferral is not a retry, so a step with no retries left waits too, such as a receive step that a late reply
  releases.
- When the step's wait budget runs out, a day by default, the engine fails the step, and a resume runs it again.

The library changes what it writes in these ways only:

- The callback state and command payloads gain fields, and never lose or rename one. A field a pod cannot do without
  is `required`. A new field never is: it has a default that does what the version before it did, since steps enqueued
  before the deploy lack it.
- The library's own state and payload types reject fields they do not know, with
  `[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]`. The Storage types they carry, such as
  `Instance` and `DataElement`, do not, since Storage adds fields to them.
- The stages of a built-in service task never change, and a built-in service task is never removed.
  `BuiltInServiceTaskStagesTests` fails on a change. New behavior comes as a new command or service task.
- The callback token's actor, the signed envelope and the format of encrypted values stay readable by the previous
  version, since a pod reads them before it can tell whether it reads the rest.

Some limits remain:

- During a deploy, a command whose meaning changed but whose shape did not can run with the old meaning.
- After a rollback, steps that the newer version wrote wait until the budget runs out, and need a resume once a version
  that reads them runs.
- A command that no running version has any more waits out the budget too, where it used to fail at once. So does a
  service task type, which used to fail once the step's retries ran out.
- Only pods with this rule defer. A pod on an earlier v9 version fails a callback it cannot read, so the first rollout
  from such a version can still fail steps that the newer version wrote.

A step names its pipeline item by position, so reshaping an app's own pipeline in flight is a problem of the same
kind. The [authoring guide](service-task-pipelines.md#redeploys-and-in-flight-workflows) leaves it to the app
developer, and the app does not guard against it. Names would not help either, since a redeploy can change what a
stage does.

- A step whose item no longer fits fails permanently with a code that names the index. It never moves to a neighboring
  item, which could read another stage's message.
- A lifecycle step enqueued by a version from before lifecycle stages carries no stage index. It runs every stage of
  the task type's pipeline in that one step, as the version that enqueued it ran the whole lifecycle. The first stage
  runs under the step's id and each later stage under an id derived from it and the stage's position, the same on
  every attempt, so calls keyed on the step id stay apart. Only the first stage can defer, since the step cannot save
  between stages; a later stage that defers fails the step permanently with `ProcessTaskStageDeferredAfterOthers`.
- A hook step runs the handlers that match when it runs, and does nothing if a redeploy removed them. A handler that
  a redeploy adds runs only where the transition already has a step for its hook. A workflow from a version that
  planned every hook step has one, but a transition planned without a handler does not.
- To recover, resume the workflow on the code that enqueued it, or abandon it. An open mailbox stays open until its
  deadline or until someone closes it.
- A reply step runs the external stage now at its index, so after a reshape it can hand a reply to another external
  stage's handler.

## Known gaps

- The workflow of an instance that was deleted because its creation failed stays as a failed workflow. When Storage
  does not confirm the release or the delete, the answer recommends `inspectInstance`. The instance may then be left
  `idle` and half-created, and its workflow cannot be resumed.
- A resume of that failed workflow, for example from the admin panel, that starts while the create request cleans up
  can lose the instance: the request releases and deletes it under the running resume. Closing this needs an engine
  operation that claims a failed workflow, so that the cleanup and a resume cannot both win.
- After the save's idempotency record expires, a step that reads a replaced element can no longer recover the
  committed save and fails with a 422. A deleted element leads to retries until the engine gives up.
- An ended process reports `idle` without asking the engine, and `process/resume` refuses it with a 409. A failure
  after the commit of the final transition therefore shows only in the failure alert, and an operator resumes the
  workflow with the engine's [resume API](../../../Runtime/workflow-engine/docs/technical-guide.md#resume).
- If a service task's type is missing from dependency injection, its mint and service task steps fail as retryable
  and never succeed.
- After the save's record expires, a retry of a service task that changed data fails the version check with a 422.
  A result-only save leaves the version unchanged, so the handler can decide again. While the engine retains the
  step ID, it prevents a second successor even if the handler chooses a different kind of workflow. Once both
  records expire, a retry can start a second successor.
