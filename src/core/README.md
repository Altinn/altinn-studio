# Core

Components that run in a Studio cluster, the control plane of Altinn Studio. The
[src folder ADR](../../docs/adr/2026-10-27-src-folder-organization.md) moves the rest of Core here over time.

- [operator](operator/README.md) is the core operator. It does the work that Studio services must not do themselves,
  such as cluster work, as durable workflows. Services such as the assistant ask it to run app code in a sandbox
  through its run API.
- [operator-runner](operator-runner/README.md) runs one command in a new microVM in the pod of each run's Job.
- [preview](preview/README.md) shows an app the way its developer is building it in Designer. It runs on a domain of
  its own, so the app's own scripts can't act on Studio.
