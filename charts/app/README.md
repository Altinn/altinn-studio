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
