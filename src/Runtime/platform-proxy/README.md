# Platform proxy

The platform proxy forwards apps' requests to the Altinn Platform's APIs from each
[runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters). It puts a platform access token that
names the app on every request, and the app's own APIM subscription key
([altinn-studio#21747](https://github.com/Altinn/altinn-studio/issues/21747)). v9 apps send neither
([ADR #18309](https://github.com/Altinn/altinn-studio/pull/18309), decision 8), and reach the platform at
`http://platform-proxy.runtime-platform-proxy.svc.cluster.local/<api>/`.

The token goes on every request, so that any platform API can start requiring it without a change to the proxy. It
replaces any token the app sent, so a request through the proxy names the app that sent it. Until the proxy signs with
a key apps can't reach ([altinn-studio#21527](https://github.com/Altinn/altinn-studio/pull/21527), step 2), an app
that holds the service owner's certificate can still sign a token itself and go around the proxy.

## Which app sent a request

The proxy knows the app by the caller's Linkerd identity, the service account it runs as in `default`. A caller is an
app only when one app Deployment, and nothing else, runs as that service account. A workload that borrows an app's
service account makes the app unknown rather than getting its key. The proxy refuses any caller it doesn't know.

Linkerd sets the identity only on connections it reads as HTTP. [linkerd.yaml](infra/kustomize/base/linkerd.yaml)
makes Linkerd refuse any other connection to the port, since one app could otherwise send another's identity. The
proxy's pods deny any port Linkerd has no policy for, so a missing policy closes the port rather than opening it.

## Subscription keys

The proxy reads each app's key from a Secret in its own namespace, named after the app's Helm release. It doesn't
care who writes it.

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

The key in the Secret replaces any key the app sent. An app without a Secret keeps the key it sent, as v8 apps send
their own. A Secret without a valid key fails the
app's requests, rather than letting through a key the app sent.

## Development

The token must match what `Altinn.Common.AccessTokenClient` issues, since the platform finds the signing key by its
key ID. The tests don't check it against .NET, so check that by hand after changing the token.

`make check` runs the checks.
