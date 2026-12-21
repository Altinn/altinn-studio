# GitHub Actions

[Workflows](../.github/workflows) define the repository's checks, builds, releases, and deployments.
Shared steps live in [composite actions](../.github/actions). Start a new workflow from an existing one for the same kind of
task, and reuse its actions and templates.

Use the component's Makefile targets or package scripts for builds and tests so developers can run the same
checks locally. The [operator checks](../.github/workflows/runtime-operator-build.yml) show this approach.

Use `self-hosted-ubuntu` for builds and tests that benefit from the
[runner image's installed tools](../src/ci/github-runner/Dockerfile) and caches.
Use `ubuntu-latest` for short checks that do not need them.

Reuse deployment templates for environment selection and artifact publishing.
The [Designer deployment](../.github/workflows/deploy-designer.yaml) shows how to combine them.
See [Environments](infrastructure/environments.md) for deployment targets and configuration sources.

Deployments push and tag Flux OCI artifacts with the [flux-artifact action](../.github/actions/flux-artifact), in the
jobs that hold each environment's approval and secrets. Flux reads the registry login from the Docker configuration
(`--provider=generic`), because Azure's credential chain can fail on a GitHub-hosted runner's managed identity
endpoint instead of falling back to the Azure CLI login. Jobs call it as `uses: $/.github/actions/flux-artifact`,
GitHub's self-repository syntax, which loads the action from the commit that is running without a checkout.

Deploy workflows have the same `concurrency` block, and a new one copies it. A push run replaces the previous push
run of that workflow, together with the environments it still has waiting for approval, so an older commit cannot be
deployed after a newer one and only the newest run waits for approval. Manual runs and re-runs are outside the group.
To take a replaced run's build to another environment, re-run its job for that environment in GitHub and approve it
there. [Deployer](../src/tools/deployer) offers only the newest run. The
[app chart deployment](../.github/workflows/deploy-runtime-app-chart.yaml) is the exception and has no block: a run
publishes the chart only when its own push changed it, so a newer run does not take an older run's chart further.

[Cache warming](../.github/workflows/cache-warm.yml) populates shared dependency caches from `main` so pull requests can
reuse them. Entries saved under one pull request cannot serve other pull requests and can evict shared entries.

## Image build contexts

An image's build context holds only what the image needs.

- Images build from `src/`, or from their own directory when they use no shared code. Only images that need the
  repository root, such as Designer, build from there.
- Each image built from `src/` or the root has a `<Dockerfile>.dockerignore` whose first line is
  `# Build context: src/` or `# Build context: repository root`. It excludes `**`, then re-includes explicit paths.
  Podman matches `**/` re-includes differently, and re-including a parent directory sends all of it.
- The `.dockerignore` of `src/` and of the root allows what any of their images needs, for Compose and plain
  `podman build`, which use it instead of an image's own. Regenerate both with `check-image-contexts.sh --write`.
- An image that compiles the shared .NET projects publishes with `/p:RunAnalyzers=false`, so its context needs no
  `.editorconfig` for analyzer rules. The build and test workflows run the analyzers. An `.editorconfig` that changes
  what the compiler reports, such as the severity of a `CS` warning, still has to be in the context.

[check-image-contexts.sh](../.github/scripts/check-image-contexts.sh) checks this in CI, for each allowlist with that first line.

## Health checks

Every service that Kubernetes runs answers its probes on the same paths, so deployments and people debugging a pod
know what each one means.

- `/health/live` answers while the process runs and checks nothing else. A failing liveness probe restarts the pod,
  and a restart doesn't bring back a dependency.
- `/health/ready` answers whether the service can serve: the service itself, and any dependency it can't serve
  without, such as its database. A failing readiness probe takes the pod out of its Service until it passes.
- `/health/startup` is for a service that starts slowly, so that the liveness probe doesn't restart it before it has
  started.
- `/health` may run every check, for people and tests. No probe uses it.

The deployment probes `/health/live` and `/health/ready`, and `/health/startup` where the service has it. Probes are
not traffic, so services leave them out of traces and request metrics ([observability](observability.md#probes)).

## Workflow names

- `deploy-<target>-<name>.yaml` deploys a service or resource when a change to it reaches `main`. The target is the
  kind of cluster it belongs to: `runtime`, `studio`, `admin` (adminservices) or `dis-core`. A service built once for
  several kinds of cluster, such as pdf3, deploys from one workflow named after where it started. Older Studio
  deployments, such as `deploy-designer.yaml`, have no target in the name.
- `release-<product>.yaml` publishes a release of a product.
- `template-*.yaml` are reusable workflows that other workflows call.
- Other workflows are named after the area and component they check, such as `runtime-pdf3-build.yml`.
- New workflows use the `.yaml` extension. `studio-components-deploy.yaml`, `apps-storybook-deploy.yaml` and the
  `.yml` files are older than these names.
