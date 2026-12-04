# App chart

The Helm chart that runs every app in the runtime clusters. The
[deploy pipeline](../../src/App/azure-pipelines/deploy-app.yaml) writes each app's `HelmRelease` with it.

## The name stays `deployment`

The chart came from [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts), where it was called
`deployment`. The names of an app's Deployment, its selector, its Service, its ServiceAccount and its container come from the
chart's name,
and Kubernetes cannot change a Deployment's selector in place. Renaming the chart would replace every app's Deployment.

Apps set the chart's values in `deployment/values*.yaml`, so a value keeps its meaning for as long as an app sets it.

## Release rings

[deploy-runtime-app-chart.yaml](../../.github/workflows/deploy-runtime-app-chart.yaml) publishes the chart and tags it
with each release ring. Each app's `HelmRelease` refers to the
[`OCIRepository`](../../infra/runtime/syncroot/base/app-chart.yaml) that follows its cluster's ring. When a ring's tag
moves, Flux upgrades every app in the ring without a deploy, so a chart change is a change to every app.

To move a ring back, run the workflow with `chart-version` set to the version the ring had. Check first that the older
chart sets every field the newer one sets. Kubernetes can keep a field that a chart stops setting: a Deployment keeps
`serviceAccountName`, from the deprecated `serviceAccount`, after Helm deletes the ServiceAccount, and its new pods
never start. So the workflow refuses charts older than 3.14.0. Undo such a change with a new chart that sets the old
value, such as `serviceAccountName: default` and `automountServiceAccountToken: true`.

## Tests

`make test` runs the [fixtures](test/fixtures) through the steps of `deploy-app.yaml`, renders them and compares them
with the [snapshots](test/snapshots), so a pull request shows what apps get. `make update-snapshots` writes them.

The fixtures are made up. Before a change reaches every app, render the deployed apps with it:
`make compare-fleet BASE=<chart>` compares it with another chart for every app in production and `tt02`. It needs the
apps' private source from [altinn-fleet](../../src/tools/altinn-fleet), so it does not run in CI.
