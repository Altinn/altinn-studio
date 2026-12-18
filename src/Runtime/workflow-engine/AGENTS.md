# AGENTS.md

- Keep a change to what apps read additive. A field or value that a released app reads keeps its meaning, and a new
  enum value must be safe for an app that reads it as unknown. Ask before you make any other change. Released app
  versions keep the models they shipped with while the engine deploys ahead of them, as
  [changing the wire contract](../workflow-engine-app/README.md#changing-the-wire-contract) explains.
- Ship a new workflow status in two releases: the first reads it, and the next writes it. During a rolling deploy, and
  after a rollback, pods on the earlier version share the database with workflows in the new status. A pod that does
  not know a status never picks up a workflow that has it, leaves it out of the active counts, and ends the app's event
  stream as if the workflow had settled.
- Some mailbox invariants look wrong and are deliberate. Read [Mailboxes](docs/technical-guide.md#mailboxes) before
  you change mailbox code, and do not fix one in passing.
- After you change markup that the dashboard generates, run the searches in [Escaping](docs/dashboard.md#escaping).
