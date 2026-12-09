# App chart

The Helm chart every app runs with. [deploy-app.yaml](../../src/App/azure-pipelines/deploy-app.yaml) writes each
app's `HelmRelease`, through the [renderer](../../src/Runtime/operator/cmd/apprelease) for a release with a runtime
version.

- The chart keeps the name `deployment` from [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts).
  The names of the Deployment, its selector and the ServiceAccount come from it, and a selector cannot change in
  place.
- Apps without a runtime version set the values in `deployment/values*.yaml`, so a value keeps its meaning while any
  app sets it.
- [deploy-runtime-app-chart.yaml](../../.github/workflows/deploy-runtime-app-chart.yaml) tags the chart per release
  ring, and apps follow their ring's tag through an [`OCIRepository`](../../infra/runtime/syncroot/base/app-chart.yaml).
  A chart change reaches every app in the ring without a deploy.

## The container of an app on runtime version 9

Each setting on the app's container asks something of the app's image:

- **User 1654 and group 1654:** the image works as Microsoft's app user in its .NET images. The chart names the uid
  so that Kubernetes can check the next setting for an image whose `USER` is a name.
- **Non-root:** the user is not 0.
- **Read-only root file system:** the app writes only to `/tmp`, an `emptyDir` on the node's disk, and to the keys
  directory.
- **No capabilities:** the app listens on ports above 1024.
- **No privilege escalation:** the app runs no setuid program.
- **The runtime's default seccomp profile:** the app makes no system call the container runtime blocks by default.

The settings are on the container, not the pod, since the pod's would also reach the containers Linkerd injects.

## The stand-in app

[test/dotnet-app](test/dotnet-app) stands in for an app on runtime version 9 in the e2e tests. Its page at
`/{org}/{app}/` shows what the runtime gave it: startup values, the runtime directory, the names of its secrets,
calls to the platform through the platform proxy and directly, and the user and permissions it runs with. The e2e
tests read the page as JSON.

The same stand-in runs in tt02 as `ttd/kjor-test`, released and deployed through Studio, so that a change to the
deploy, the chart, the runtime operator or the platform proxy can be checked there by opening the app.
`make sync-test-app APP=<checkout of ttd/kjor-test>` copies the stand-in into a checkout of that repository, which
keeps its own `deployment/app.yaml` and `App/config`.
