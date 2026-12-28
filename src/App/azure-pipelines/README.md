# App pipelines

Designer queues [build-app.yaml](build-app.yaml) to build an app image and [deploy-app.yaml](deploy-app.yaml) to
publish its deployment artifacts. Building an app image requires Docker. Deploying an existing release does not.

An app on a runtime version may leave out its Dockerfile. Designer accepts such a release when the app's files give
a line of base images, and the build uses that line's [default Dockerfile](../base-images/README.md) from the
pipeline's own commit. It fetches the Dockerfile only for such an app, so the build of an app with a Dockerfile checks
out nothing. It labels the image as having the default packaging. An image built with the app's own Dockerfile can't
have that label, so the runtime can rely on it.

## Deploy agent

The deploy pipeline uses a Linux agent with Azure CLI, Bash, Git, curl, jq, Python 3, tar and yq.
The agent must reach Gitea, the service owner's ACR, GitHub releases and GHCR, and retain the Azure
service connection used by the pipeline.

The pipeline installs a checksum-pinned `crane` binary under the agent's temporary directory. It reads the app's
linux/amd64 image configuration directly from ACR, without downloading app layers. ACR credentials come from
`az acr login --expose-token`, are passed on stdin and are removed after the lookup. A lookup or label validation
failure stops the deployment; it must not silently remove Maskinporten scopes.

For a release with a runtime version, the pipeline resolves the last ring's renderer image to a digest and extracts
its static `/apprelease` binary. It runs that binary with the subscription key in its environment, rather than
starting a container. The renderer parses the release labels and writes manifests; it does not execute app code.
It runs with the agent's permissions and network access, so use a dedicated agent identity. The image must contain
a binary for the agent's architecture. The renderer publishing workflow currently builds linux/amd64, so use amd64
agents for these releases.

Syncroot-only deployments skip app image inspection and rendering. All deploy jobs use the
[pool configured in the deploy pipeline](deploy-app.yaml#L52-L53). Before either artifact push, the job downloads
the pinned Flux CLI release directly and verifies its checksum. This avoids GitHub release metadata lookups
from agents sharing an outbound IP. Each publish task signs in to ACR through the Azure CLI service connection and gives Flux a temporary registry credential file.

## Tests

With Node.js, Python 3, jq and yq installed:

```sh
node --test src/App/azure-pipelines/deploy-app.test.mjs
```

Run from the repository root. The tests execute the pipeline's shell steps with registry doubles and an unusable
Docker command. The [app chart tests](../../../charts/app/README.md) additionally compare rendered manifests with
fixtures; run `make -C charts/app test` with Go, Helm and `kubectl` installed.
