# Platform proxy

The platform proxy forwards apps' requests to the Altinn Platform's APIs from each service owner's
[runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters). It adds the app's own APIM
subscription key and a platform access token that names the app
([altinn-studio#21747](https://github.com/Altinn/altinn-studio/issues/21747)), so v9 apps send neither
([ADR #18309](https://github.com/Altinn/altinn-studio/pull/18309), decision 8). v9 apps reach it at
`http://platform-proxy.runtime-platform-proxy.svc.cluster.local/<api>/`.

What it uses:

- The app chart gives each app its own service account, and the proxy knows the app by that account's Linkerd
  identity ([identity](internal/identity/identity.go)). The proxy's [Linkerd policy](infra/kustomize/base/linkerd.yaml)
  makes Linkerd refuse connections it can't read as HTTP, since Linkerd sets the identity only on those.
- The app chart writes each app's key as a Secret in the proxy's namespace, named after the app's Helm release, with
  the key in `apim-subscription-key`.
- The proxy signs with the `accesstoken` certificate in `default`, the one apps mount. Until the proxy signs with a
  key apps can't reach ([altinn-studio#21527](https://github.com/Altinn/altinn-studio/pull/21527), step 2), an app
  can still sign its own token and go around the proxy.

The runtime gateway's health check calls the proxy's health port, so a cluster whose proxy can't reach the platform
reports unhealthy.

## Deployment

The [runtime syncroot](../../../infra/runtime/syncroot/base/platform-proxy.yaml) creates the proxy's namespace and
Flux objects in every runtime cluster.
[`deploy-runtime-platform-proxy.yaml`](../../../.github/workflows/deploy-runtime-platform-proxy.yaml) builds the image,
publishes the [manifests](infra/kustomize) and tags them for each ring.

## Development

The [Makefile](Makefile) defines the build and test commands. `make check` runs them all. The proxy runs only in a
cluster, since it reads the Kubernetes API with its pod's service account.

The token must match what `Altinn.Common.AccessTokenClient` issues, since the platform finds the signing key by its key
ID. The tests don't check that, so compare with .NET by hand after changing the token.
