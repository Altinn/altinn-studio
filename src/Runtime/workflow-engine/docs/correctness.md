# Correctness

This page states what the engine promises, what each promise rests on, and how we check it. The
[technical guide](technical-guide.md) explains how the engine keeps each promise. Read this page before you change
how the engine claims, writes back or releases work, and when you need to know what an app can rely on.

Every promise holds only while its [assumptions](#assumptions) hold. The ones about time are the easiest to break
without noticing, because nothing fails when they do: two workers simply run the same step.

## Safety

These promises hold in every committed state of the database, at any moment. Each table names what checks a
promise: an invariant from `EngineInvariants`, which the tests check after every database test (see
[Invariant check](test.md#invariant-check)), or the tests that cover it.

### Leases

A worker claims a workflow by setting it `Processing` and stamping a new lease token on the row. Every write the
worker makes after that, including heartbeats, matches the token on the row, so a write from a worker that has lost
the workflow changes nothing.

| Promise                                                                      | Checked by                                                           |
| ---------------------------------------------------------------------------- | -------------------------------------------------------------------- |
| A workflow holds a lease and a heartbeat exactly while it is `Processing`.   | `workflow.lease-iff-processing`, `workflow.heartbeat-iff-processing` |
| Once the lease on a row changes, no write from the earlier holder lands.     | `LeaseTokenTests`, `EngineLeaseTokenTests`                           |
| A worker cancels a command at the first heartbeat that finds its lease gone. | `EngineLeaseTokenTests`, `InFlightTrackerTests`                      |

The second promise does not depend on clocks. It holds even when a worker is paused for an hour, also between its
claim and the load that follows: the worker runs only the rows that still hold the token its own claim stamped.

What a lease does **not** promise is that only one worker runs a step. A worker starts a step's command without waiting
for the write that marks the step started. Nothing waits on that write, so a refusal there tells the worker nothing. A
heartbeat that matches nothing cancels the running command. A write-back that matches nothing comes after the command
has returned, so the worker discards its result without writing. So a worker that lost its lease cancels its command at
its first heartbeat that reaches the database. A heartbeat starts one `HeartbeatInterval` after the previous one
finished, so the one that finds the loss can start up to an interval plus one slow heartbeat later, and the stop also
waits for the database to answer it. A worker that cannot reach the database, but can still reach the app, runs on until
it can. A command that ignores cancellation runs to its end, but its result is still discarded. Whether two workers ever
hold the same workflow at once depends on [time](#clocks-and-pauses).

### Steps

| Promise                                                                                                     | Checked by                                  |
| ----------------------------------------------------------------------------------------------------------- | ------------------------------------------- |
| A workflow runs its steps in order: a completed step has only completed steps before it.                    | `step.completed-in-order`                   |
| A completed workflow completed every step.                                                                  | `workflow.completed-has-completed-steps`    |
| A step's command can run **more than once**. A retry, a reclaim, a resume and a deferral each run it again. | Not checked: it is what the app must handle |

### Dependencies

| Promise                                                                                | Checked by                                                     |
| -------------------------------------------------------------------------------------- | -------------------------------------------------------------- |
| A workflow starts only after every dependency is terminal.                             | Tests of single cases, such as `CancellationDeferralRaceTests` |
| A workflow completes only if each dependency completed or was abandoned before it ran. | `workflow.completed-after-dependencies`                        |

A dependency that a caller resumes after its dependent ran changes status after the fact, so the check leaves out
dependencies that have been resumed. It reads only the current state, not when the resume happened, so it also misses a
dependent that completed after a dependency that had been resumed and then failed.

### Mailboxes

The [mailbox section](technical-guide.md#mailboxes) of the guide gives the reasons. The promises are:

| Promise                                                                                        | Checked by                                                                                 |
| ---------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------ |
| Both logs are gapless, and their counters count them.                                          | `mailbox.deliveries-gapless`, `mailbox.receivers-gapless`                                  |
| The deadline is fixed at mint and never moves.                                                 | `mailbox.deadline-fixed-at-mint` (state only)                                              |
| Every receive workflow holds a position in its mailbox, for as long as the mailbox exists.     | `mailbox.receiver-registered`                                                              |
| A parked receiver has no message at its position, and its mailbox is open.                     | `mailbox.held-receiver-parked`, `mailbox.wake-not-lost`, `mailbox.closure-releases-parked` |
| A released receiver has either its message or a closed mailbox, and that answer never changes. | `mailbox.released-meaning-frozen`, `mailbox.runnable-receiver-released` (state only)       |

The invariant check sees one state at a time, so for the two promises marked "state only" it checks what each state
must look like, not that nothing changed between states. It checks that the deadline equals the mint time plus the
timeout, and that a receiver that can run was released and has its message or a closed mailbox. A write that moved the
deadline and the timeout together, or that delivered a message after a receiver saw its mailbox closed, would pass.
Only tests of single cases cover those changes.

## Liveness

These promises say that something eventually happens. Nothing proves them, and the tests cover only the cases they
name.

- A workflow whose worker dies is put back in the queue once its last heartbeat is older than `StaleWorkflowThreshold`,
  within one more `MaintenanceInterval`. A later fetch claims it once it is eligible and picked: a fetch takes a limited
  batch and skips locked rows, so a busy engine, a backoff or a namespace throttle can delay the claim. After
  `MaxReclaimCount` reclaims the engine fails it instead.
- A parked receiver is released by its message, or at the latest one `MailboxSweepInterval` after its deadline.
- A canceled workflow that is running has its command's cancellation token signaled within one
  `CancellationWatcherInterval`. It stops as fast as the command honors the token. A canceled workflow that is not
  running is marked `Canceled` on the next fetch, once its dependencies are terminal. A parked receiver is not fetched,
  so canceling one takes effect only after its message or its closed mailbox releases it.
- A workflow in `Waiting` or `Requeued` runs again once its backoff has passed, unless the namespace's circuit breaker
  holds it.

Each interval above counts from when its loop wakes. The loop's own database work comes on top, and so does its backoff
after a failed run, so a slow or failing database stretches every bound.

A dependent waits for as long as its dependency runs. The engine sets no limit of its own on that wait.

## Assumptions

### Clocks and pauses

The worker stamps `heartbeat_at` with its own clock. The maintenance sweep on any pod reclaims a workflow when its
own clock says the heartbeat is older than `StaleWorkflowThreshold`. Only one worker runs a workflow at a time as
long as, for every worker:

> 2 × the heartbeat interval + 2 × the longest heartbeat write + the longest pause + the clock skew between pods <
> `StaleWorkflowThreshold`

A heartbeat skips its write when the row was written within the last interval, because a claim or a write-back stamps
the heartbeat too. When such a write lands just after a heartbeat, the next heartbeat skips, and the one after it writes
almost two intervals after that stamp. A heartbeat also stamps its time before it waits for a database connection, and
keeps that time through retries, and the next one starts an interval after the previous one returns, so the longest
heartbeat counts twice. A write-back stamps its time just as early, but no write moves `heartbeat_at` back, so a
write-back that lands late does not undo a newer heartbeat. A pause is anything else that stops heartbeats from landing
while the worker keeps running: a long garbage collection, a starved CPU, or a lost database connection.

A cancel request is the exception: the inequality does not cover it. It counts as a recent write but does not stamp the
heartbeat, so one more heartbeat can skip. With the defaults that uses up the whole margin, and the sweep can reclaim
the workflow of a live worker. The worker that claims it next marks it `Canceled` without running a command, but if the
workflow has reached `MaxReclaimCount`, the sweep marks it `Failed` instead. A command that ignores cancellation can
still be running if a caller then resumes the workflow.

Because no write moves `heartbeat_at` back, a heartbeat stamped while the worker's clock ran ahead stays ahead after the
clock is corrected. If that worker then dies, the sweep reclaims its workflows later by as much as the clock was ahead.

The engine only checks that the threshold is greater than the interval. With the defaults, 10 and 30 seconds, the
inequality leaves about 10 seconds for slow heartbeats, pauses and skew.

When the inequality breaks, the sweep reclaims a live worker's workflow and another worker claims it. Both run the same
step's command, possibly at the same time, until the first worker's next heartbeat finds the lease gone and cancels its
command. The lease keeps the database consistent, and only one result is kept. The command's side effect happens twice,
so apps must be safe against that anyway (see [Apps](#apps)). A worker that is paused over and over can also be failed
as poisoned after `MaxReclaimCount` reclaims, although it never crashed.

Clocks also decide when a backoff, a deferral, a mailbox deadline or a throttle ends, since the pod that sets a time
and the pod that compares it can differ. Skew there moves when something happens by as much as the skew. It
never breaks a safety promise.

### PostgreSQL

- One primary serves every read and write. The engine never reads from a replica.
- A statement sees one snapshot under `READ COMMITTED`, and a row lock serializes writers to that row. The mailbox
  promises depend on this, because each decision is one statement or happens under the mailbox's row lock.
- `NOTIFY` only speeds things up. Every promise holds if a notification is lost.
- Only the engine writes to the `engine` schema, apart from migrations. A row an operator edits by hand can break any
  promise on this page.

### Apps

- A command is safe to run more than once for the same step. The callback carries the step's id, which stays the same
  across every attempt and makes a ready idempotency key. A delivery's `idempotencyKey` does the same for a mailbox
  message.
- An app's callback token outlives the longest a workflow can take. `CallbackTokenLifetimeInvariantTests` pins the bound
  for a receive workflow from its own enqueue, including its park, waits, retries and a resume, from the engine's
  default settings and default retry strategy. A host that raises those settings, or a step with its own retry strategy,
  can go past the bound without failing the test. Time spent waiting on dependencies is not in that bound, because the
  engine sets no limit on it, so a dependent that waits long enough can start with an expired token.

## What we do not check

- Races are covered by tests written for each race we know of, such as `CancellationDeferralRaceTests`. Nothing
  explores interleavings we have not thought of.
- Liveness is not checked beyond the tests that name it.
- The invariant check finds a test's database through `IEngineDatabaseFixture`, and fails a test whose class or fixture
  holds a `PostgreSqlContainer` field, instance or static, without it. A database a test reaches some other way goes
  unchecked.
- `IEngineRepository.UpdateWorkflow` writes a status without matching the lease. Only tests call it.
