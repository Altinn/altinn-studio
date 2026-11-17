# Core

Components that run in a Studio cluster, the control plane of Altinn Studio. The
[src folder ADR](../../docs/adr/2026-10-27-src-folder-organization.md) moves the rest of Core here over time.

- [operator](operator/README.md) does work that Studio services must not do themselves, such as running app code in
  a sandbox, as durable workflows.
- [operator-runner](operator-runner/README.md) runs one command in a new microVM in the pod of each run's Job.
- [preview](preview/README.md) shows an app the way its developer is building it in Designer. It runs on a domain of
  its own, so the app's own scripts can't act on Studio.
