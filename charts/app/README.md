# App chart

The Helm chart every app runs with. [deploy-app.yaml](../../src/App/azure-pipelines/deploy-app.yaml) writes each
app's `HelmRelease`. For a release whose image has a runtime version, the
[renderer](../../src/Runtime/operator/cmd/apprelease) writes it from the app spec on the image, and the chart gives
the app that runtime version's setup from the [app contract](../../src/common/app-contract).

- The chart keeps the name `deployment` from [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts).
  The names of the Deployment, its selector and the ServiceAccount come from it, and a selector cannot change in
  place.
- Apps without a runtime version set the values in `deployment/values*.yaml`, so a value keeps its meaning while any
  app sets it. An app with one gets only the values the renderer sets.
- [deploy-runtime-app-chart.yaml](../../.github/workflows/deploy-runtime-app-chart.yaml) tags the chart per release
  ring, and apps follow their ring's tag through an [`OCIRepository`](../../infra/runtime/syncroot/base/app-chart.yaml).
  A chart change reaches every app in the ring without a deploy.

## Tests

- `make test` renders the [fixtures](test/fixtures) through `deploy-app.yaml`'s steps or the renderer, and compares
  them with [the snapshots](test/_snapshots), which it writes outside CI.
- `make test-e2e` installs and upgrades apps through Flux in [devenv](../../src/Runtime/devenv/README.md)'s cluster,
  which has no IPv6.
- `make compare-fleet APPS=<dir> BASE=<chart>` renders every deployed app with both charts, and fails when an app
  renders differently. The apps' source from [altinn-fleet](../../src/tools/altinn-fleet) is private, so it runs only
  locally.
