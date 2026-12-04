# App chart

The Helm chart that runs every app in the runtime clusters. The
[deploy pipeline](../../src/App/azure-pipelines/deploy-app.yaml) writes a `HelmRelease` per app, with values from the
app's `deployment/values*.yaml` and the deploy's own.

## The name stays `deployment`

The chart is called `deployment`, as it was in [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts),
where versions up to 3.13.0 came from. The Deployment's name, its selector, the Service, the ServiceAccount and the
container all take their names from the chart's name, and Kubernetes cannot change a Deployment's selector in place.
Renaming the chart would replace every app's Deployment.

For the same reason, values that apps set in `deployment/values*.yaml` keep their meaning. Every value in
[values.yaml](values.yaml) is one some app may set.

## How apps get it

Each push to `main` that changes the chart publishes it to
`oci://altinncr.azurecr.io/studio-apps/app-chart/deployment`, with the commit in the version's build metadata, such as
`3.13.0+6cb744006b`. [deploy-runtime-app-chart.yaml](../../.github/workflows/deploy-runtime-app-chart.yaml) then tags
it with each release ring, as other runtime components are released.

The `OCIRepository` `app-chart` in each runtime cluster's `default` namespace follows its ring's tag
([app-chart.yaml](../../infra/runtime/syncroot/base/app-chart.yaml)), and every app's `HelmRelease` refers to it
through `chartRef`. When a ring's tag moves, Flux upgrades every app in the ring's clusters, without a deploy.
helm-controller sets the chart version's build metadata to the artifact's digest, so the `chart` label changes with
every release. Nothing else changes unless the templates do, and the pods restart only when the pod template changes.

To move a ring back, run the workflow with `chart-version` set to the version it had.

## Tests

`make test` renders the [fixtures](test/fixtures) through the steps of `deploy-app.yaml`, as a deploy to each
environment in their `case.yaml` would, compares the output with the [snapshots](test/snapshots), and validates it
against the Kubernetes and CRD schemas. A change to the chart or to the deploy changes the snapshots, so the pull
request shows what every app in that situation gets. `make update-snapshots` writes them.

The fixtures are made up, and stand for what deployed apps set. Before a change that every app gets, render the real
apps with it. The apps' source is private: with a checkout of it from
[altinn-fleet](../../src/tools/altinn-fleet), `make compare-fleet BASE=<chart>` renders every app in production and
`tt02` with the chart it runs today and with this one, and groups the apps by how their output differs.
