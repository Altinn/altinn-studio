# devenv

devenv runs a Kind cluster set up like a service owner's
[runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters), for development and tests. It
should match the environment that apps and the runtime services run in.

The e2e testers of the [gateway](../gateway/README.md), the [operator](../operator/README.md) and
[pdf3](../pdf3/README.md) start their clusters with devenv, so a change here can change how those services behave
under test. Their CI workflows run when devenv changes. After a change, run the e2e tests of the services that use
what you changed.

[studioctl](../../cli/README.md) uses devenv's container and resource packages to run the local environment.

## Versions

[runtime-cluster.json](pkg/runtimecluster/runtime-cluster.json) holds the versions the fixture takes from the runtime
clusters: Kubernetes, Flux and the platform team's charts. Change them when the clusters change, not when upstream
releases.

- The charts are in the platform team's packages in
  [dis-way/gitops-manifests](https://github.com/dis-way/gitops-manifests), which reach the runtime clusters ring by
  ring. `make update-runtime-cluster` takes the versions of the file's ring, and prints the packages' changelogs for
  the pull request. A package without a chart is one the fixture has its own objects for. Compare those with the
  changelog.
- Kubernetes' minor version is `kubernetesversion` in the platform team's
  [Terraform modules](https://dev.azure.com/brreg/altinn-apps-ops/_git/terraform-modules) for the runtime clusters.
  Flux has no such source: it is the AKS extension there, which Azure upgrades. Read both from the clusters with
  [health](../../tools/health/README.md), and set `verified` to the day you did. For Flux, read the images of the
  deployments in `flux-system` and match the controllers' versions to a Flux release.

## Monitoring

With `IncludeMonitoring` (`--monitoring` on the fixture and on the pdf3, operator and gateway testers), the fixture
also deploys the platform observability pipeline from `infra/observability`. The
[local overlays](../../../infra/observability/local/README.md) adapt production's manifests for the fixture, so when
production's manifests change, change those overlays rather than the fixture. `make test` renders them.
