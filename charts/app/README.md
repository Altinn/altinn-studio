# App chart

The Helm chart every app runs with. [deploy-app.yaml](../../src/App/azure-pipelines/deploy-app.yaml) writes each
app's `HelmRelease`.

- The chart keeps the name `deployment` from [altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts).
  The Deployment's name and selector come from it, and a selector cannot change in place.
- Apps set the values in `deployment/values*.yaml`, so a value keeps its meaning while any app sets it.
- [deploy-runtime-app-chart.yaml](../../.github/workflows/deploy-runtime-app-chart.yaml) tags the chart per release
  ring, and apps follow their ring's tag through an [`OCIRepository`](../../infra/runtime/syncroot/base/app-chart.yaml).
  A chart change reaches every app in the ring without a deploy. `chart-version` moves a ring back.

## Tests

- `make test` renders the [fixtures](test/fixtures) through `deploy-app.yaml`'s steps and compares them with
  [the snapshots](test/_snapshots), which it writes outside CI.
- `make test-e2e` installs and upgrades apps through Flux in [devenv](../../src/Runtime/devenv/README.md)'s cluster,
  which has no IPv6.
- `make compare-fleet APPS=<dir> BASE=<chart>` renders every deployed app with both charts. The apps' source from
  [altinn-fleet](../../src/tools/altinn-fleet) is private, so it runs only locally.
