# Use version-based admission for instance mutations

- Status: Accepted
- Deciders: Team Altinn Studio
- Date: 21.05.2026

## Result

- **Blob uploads**: U1. An upload goes to a new blob version that becomes current only at commit, as described in [Use Storage-owned references to immutable data element content](./2026-05-20-immutable-data-element-blob-references.md).
- **Mutation admission**: M1. Storage commits a mutation only if the versions the caller based it on are still current. Each version guards its own scope. A process status marks transitions, and workflow saves carry idempotency keys.

The instance lock and data element locking are not part of the model, and v9 apps use neither.

## Problem context

Several races affect an instance:

- A process transition must own the instance while it runs. Writes from outside the transition must not change the state it works on.
- When two requests load, modify and save the same data element, the last full save silently drops the other's change.
- The frontend can act on a stale copy of the instance.
- A slow request, usually an upload, can start in one task and finish after the process has left that task.
- A workflow step retried after an ambiguous failure must not apply its save twice.

v8 apps take the instance lock while moving the process and lock a task's data elements when the task ends. Neither stops every other writer, and nothing in Storage stops a slow upload from becoming current after its task has ended.

## Decision drivers

- B1: Stale or zombie workflow saves are rejected.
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

- Good, because a rejected commit after an upload exposes nothing (B2, B3), with no transaction or lock during the upload (B5) and no timeout (B7).
- Bad, because rejected uploads leave blobs to delete.

### U2: In-flight upload table

- Good, because it models the slow upload directly without holding a transaction.
- Bad, because an abandoned row blocks work until it expires, and an expiry that is too short ignores an upload that is still running (B7).
- Bad, because it is a second admission protocol, and its scopes must match the mutation scopes exactly.

### U3: Row lock during upload

- Good, because it is simple, and PostgreSQL releases the lock if the connection dies.
- Bad, because transactions and connections are held for the whole upload, and the lock blocks writes to unrelated data elements (B4, B5).

### M1: Scoped versions

- Good, because each version guards its own scope: writes to different data elements do not conflict (B4), and a workflow save fails on any other change to the instance (B1).
- Good, because idempotency keys and version checks tell a safe retry from a stale one (B6), and correctness depends only on committed versions (B7).
- Bad, because callers must send the right preconditions and handle 409 and 412 by reloading or retrying.
- Bad, because it depends on U1.

### M2: Instance lock, reject on contention

- Good, because it reuses the existing instance lock.
- Bad, because it serializes independent writes and rejects on any contention (B4, B5).
- Bad, because crash recovery depends on the lock expiring (B7), and retries still need a separate mechanism (B6).

### M3: Instance lock, wait on contention

- Same as M2, except that quick concurrent requests usually wait instead of being rejected, and a waiting request holds a worker until the lock frees or the wait times out.

## Implementation

Storage returns three versions, and callers send them back as preconditions. A mismatch gets 412.

| Version                        | Changes on                                               | Response / request header                                  |
| ------------------------------ | -------------------------------------------------------- | ---------------------------------------------------------- |
| Instance version               | every guarded write to the instance or its data elements | `Instance-Version` / `If-Instance-Version-Match`           |
| Process-state version          | process changes only                                     | `Process-State-Version` / `If-Process-State-Version-Match` |
| Blob version, per data element | content writes to that element                           | `ETag` / `If-Match`, `expectedCurrentBlobVersion`          |

Read status and the standalone data-values endpoint are outside the model: they change neither the instance version nor the process-state version, and ignore the process status.

`POST …/instances/{instanceOwnerPartyId}/{instanceGuid}/mutations` commits data element creates, updates and deletes together with instance fields and process state. Uploaded parts are staged as blob versions first. The commit is one short transaction that locks the instance row.

- **Transitions.** `process.status` is `idle` or `processing`. A process/next workflow first sets `processing`, fenced on the instance and process-state versions. While it is set, Storage refuses with 409 every write that does not expect `processing`. Workflow saves send `expectedProcessStatus: processing`, both of those versions and an `Idempotency-Key` (the step id), and the last step sets `idle` again. The workflow engine runs an instance's workflows one at a time in one collection per instance, so no instance lock is needed.
- **Task-bound writes.** An element of a data type with `taskIds` can only be created, updated or deleted while the current task is in `taskIds`. Otherwise the write gets 409. Storage checks this against the instance it loaded and fences the commit on that instance's process-state version, so a transition in between fails the write with 412. This replaces locking a task's data elements when the task ends. v9 user saves also send the process-state version of the instance they loaded. PATCH accepts it from the client as `expectedProcessStateVersion`, which the frontend does not send yet.
- **Load-modify-save.** v9 reads form data with the blob version it expects and sends that version as `expectedCurrentBlobVersion` for each element it updates. A concurrent write to the same element fails with 412, and writes to other elements do not conflict.
- **Idempotency.** A key requires `If-Instance-Version-Match`. `storage.instance_mutation_idempotency` stores the key with the version the save consumed, the version it produced, the ids of the elements it created and an optional `callerResult` of up to 4096 characters. A retry with the same key and expected version is replayed while the produced version is still current. After that, the retry gets 412. Request content is not compared, so the first committed save wins and the retry's uploads are deleted. A request with a key and no operations is a lookup: it commits nothing and returns the replay, or 204 if nothing was committed under the key. Records are kept for at least 48 hours.

Storage still serves the instance lock and the `locked` flag for v8 apps. In the mutation endpoint, `locked` does not block deletes or updates of task-bound data types.
