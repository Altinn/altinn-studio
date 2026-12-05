# Platform proxy

The platform proxy forwards apps' requests to the Altinn Platform's APIs from each
[runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters). It puts the app's own APIM
subscription key and a platform access token that names the app on each request
([altinn-studio#21747](https://github.com/Altinn/altinn-studio/issues/21747)), so v9 apps send neither
([ADR #18309](https://github.com/Altinn/altinn-studio/pull/18309), decision 8). Apps reach it at
`http://platform-proxy.runtime-platform-proxy.svc.cluster.local/<api>/`.

Until the proxy signs with a key apps can't reach
([altinn-studio#21527](https://github.com/Altinn/altinn-studio/pull/21527), step 2), an app that holds the service
owner's certificate can still sign its own token and go around the proxy.

## Which app sent a request

The proxy knows the app by its Linkerd identity: the service account that one app Deployment, and nothing else, runs
as in `default`. Linkerd sets the identity only on connections it reads as HTTP, so
[linkerd.yaml](infra/kustomize/base/linkerd.yaml) makes Linkerd refuse any other connection. Without it, one app
could send another's identity.

## Subscription keys

Each app's key is a Secret in the proxy's namespace, named after the app's Helm release:

```yaml
apiVersion: v1
kind: Secret
metadata:
  namespace: runtime-platform-proxy
  name: ttd-my-app
  labels:
    altinn.studio/platform-proxy: subscription-key
stringData:
  subscription-key: <the primary key of the APIM subscription ttd-my-app>
```

## Development

The token must match what `Altinn.Common.AccessTokenClient` issues, since the platform finds the signing key by its
key ID. The tests don't check that, so compare with .NET by hand after changing the token.

`make check` runs the checks.
