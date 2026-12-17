# Use version-based admission for instance mutations

- Status: Accepted
- Deciders: Team Altinn Studio
- Date: 21.05.2026

## Result

- **Blob uploads**: U1. An upload goes to a new blob version that becomes current only at commit, as described in [Use Storage-owned references to immutable data element content](./2026-05-20-immutable-data-element-blob-references.md).
- **Mutation admission**: M1. Storage commits a mutation only if the versions the caller sends as preconditions are still current. Each version guards its own scope. A process status marks transitions, and workflow saves carry idempotency keys.

The instance lock and data element locking are not part of the model, and the v9 app libraries use neither.

## Problem context

Several races affect an instance:

- A process transition must own the instance while it runs. Writes from outside the transition must not change the state it works on.
- When two requests load, modify and save the same data element, the last full save silently drops the other's change.
- The frontend can act on a stale copy of the instance.
- A slow request, usually an upload, can start in one task and finish after the process has left that task.
- A workflow step retried after an ambiguous failure must not apply its save twice.

v8 apps take the instance lock while moving the process and lock a task's data elements when the task ends. Neither stops every other writer, and nothing in Storage stops a slow upload from becoming current after its task has ended.

## Decision drivers

- B1: A workflow save based on an outdated instance, such as one from a superseded run, is rejected.
- B2: A task-bound write that has not committed when the process starts leaving the task is rejected.
- B3: Concurrent load-modify-save on the same data element does not lose changes.
- B4: Writes to different data elements do not conflict.
- B5: No long transactions or row locks around uploads, and little broad lock contention.
- B6: Retries after ambiguous failures are safe.
- B7: Correctness does not depend on a timeout expiring.

## Alternatives considered

Blob uploads:

- U1: Immutable blob versions. A rejected commit leaves its upload unreferenced.
- U2: A table of in-flight uploads with expiry, which conflicting operations check.
- U3: Lock the instance row while the upload runs.

Mutation admission:

- M1: Scoped versions that callers send as commit preconditions.
- M2: Serialize writes through the instance lock and reject on contention.
- M3: As M2, but wait a few seconds for the lock before rejecting.

## Pros and cons

### U1: Immutable blob versions

- Good, because Storage can reject a write after its upload without changing the current content, with no transaction or lock during the upload (B5) and no timeout (B7).
- Bad, because rejected uploads leave blobs to delete.

### U2: In-flight upload table

- Good, because it models the slow upload directly without holding a transaction (B5).
- Bad, because an abandoned row blocks work until it expires, and an expiry that is too short ignores an upload that is still running (B7).
- Bad, because it is a second admission protocol, and its scopes must match the mutation scopes exactly.

### U3: Row lock during upload

- Good, because it is simple, and PostgreSQL releases the lock if the connection dies (B7).
- Bad, because transactions and connections are held for the whole upload, and the lock blocks writes to unrelated data elements (B4, B5).

### M1: Scoped versions

- Good, because each version guards its own scope: a workflow save fails if anything else changed the instance (B1), a transition fails task-bound writes in flight (B2), a concurrent write to the same data element fails (B3), and writes to different data elements do not conflict (B4).
- Good, because idempotency keys and version checks tell a safe retry from a stale one (B6), and correctness depends only on committed versions (B7).
- Bad, because callers must send the right preconditions and handle 409 and 412 by reloading or retrying.
- Bad, because it depends on U1.

### M2: Instance lock, reject on contention

- Good, because it reuses the existing instance lock.
- Bad, because it serializes independent writes and rejects on any contention (B4, B5).
- Bad, because crash recovery depends on the lock expiring (B7), and retries still need a separate mechanism (B6).

### M3: Instance lock, wait on contention

- Same as M2, except that quick concurrent requests usually wait instead of being rejected, and a waiting request holds a worker until the lock frees or the wait times out.

## Implementation notes

Storage returns three versions, and callers send them back as preconditions. A mismatch gets 412.

| Version                        | Changes on                                                           | Response / precondition                                                   |
| ------------------------------ | -------------------------------------------------------------------- | ------------------------------------------------------------------------- |
| Instance version               | every write to the instance or its data elements, except those below | `Instance-Version` / `If-Instance-Version-Match`                          |
| Process-state version          | process changes only                                                 | `Process-State-Version` / `If-Process-State-Version-Match`                |
| Blob version, per data element | content writes to that element                                       | `ETag` / `If-Match`, or `expectedCurrentBlobVersion` in the mutation body |

Read status, file scan results and the standalone data-values endpoint are outside the model: they change neither the instance version nor the process-state version, and ignore the process status.

`POST …/instances/{instanceOwnerPartyId}/{instanceGuid}/mutations` commits data element creates, updates and deletes together with instance fields. A mutation that changes the process state cannot also write data elements. Storage stages uploaded parts as blob versions first, and the commit is one short transaction that locks the instance row.

- **Transitions.** `process.status` is `idle` or `processing`. A process/next workflow first sets `processing`, fenced on the instance and process-state versions. While it is set, Storage refuses with 409 every write that does not expect `processing`. Workflow saves send `expectedProcessStatus: processing`, both of those versions and an `Idempotency-Key` (the step id). The workflow's last step sets `idle` again. When a service task follows, its continuation workflow does that instead. The app puts an instance's process/next workflows in one workflow-engine collection, which runs them one after another, so no instance lock is needed. Auxiliary workflows for side effects, such as events, run outside that order.
- **Task-bound writes.** An element of a data type with `taskIds` can only be created, updated or deleted while the current task is in `taskIds`. Otherwise the write gets 409, except that elements of a data type with `autoDeleteOnProcessEnd` can still be deleted after the process has ended. The mutation endpoint and `PUT …/data/{dataGuid}` check this against the instance Storage loaded and fence the commit on its process-state version, so a transition in between fails the write with 412. `POST …/data` and `DELETE …/data/{dataGuid}` fence only on a version the caller sends. This replaces locking a task's data elements when the task ends. v9 user saves also send the process-state version of the instance the app loaded. The app's multi-element `PATCH …/data` accepts it from the client as `expectedProcessStateVersion`, which the frontend does not send yet.
- **Load-modify-save.** The v9 unit of work reads form data with the blob version it expects and sends that version as `expectedCurrentBlobVersion` for each element it updates. If another write changed the element, Storage answers 412 and the app answers 409. Writes to other elements do not conflict. Elements written before versioning have no blob version and are not fenced.
- **Idempotency.** A key requires `If-Instance-Version-Match`. `storage.instance_mutation_idempotency` stores the key with the version the save was based on, the version it produced, the ids of the elements it created and an optional `callerResult`, which a replay returns. A retry with the same key and expected version is replayed while the produced version is still current. After that, the retry gets 412. Request content is not compared, so the first committed save wins and the retry's uploads are deleted. A save with only a `callerResult` records a step's decision without changing either version. A request with a key and no operations is a lookup: it commits nothing and returns the replay. If nothing was committed under the key, it returns 204 while the versions still match, and 412 otherwise. A retried workflow step uses the lookup to follow an earlier attempt's save instead of running again. Storage keeps records for at least 48 hours.

Storage still serves the instance lock and the `locked` flag for v8 apps, but ignores `locked` on deletes and on elements of data types with `taskIds`.
