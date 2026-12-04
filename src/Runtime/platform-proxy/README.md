# Platform proxy

The platform proxy forwards apps' requests to the Altinn Platform's APIs. It runs in each
[runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters), and adds what the platform requires of
a request from an app ([altinn-studio#21747](https://github.com/Altinn/altinn-studio/issues/21747)):

- the app's own APIM subscription key, so APIM counts quotas per app
- a platform access token with the service owner as issuer and the app in `urn:altinn:app`, signed with the cluster's
  `accesstoken` certificate, as the app libraries sign theirs

v9 apps send neither ([ADR #18309](https://github.com/Altinn/altinn-studio/pull/18309), decision 8). An app uses the
proxy once its runtime configuration points the platform's endpoints at it:

| Setting                               | Value                                                                                   |
| ------------------------------------- | --------------------------------------------------------------------------------------- |
| `PlatformSettings:Api<Name>Endpoint`  | `http://platform-proxy.runtime-platform-proxy.svc.cluster.local/<api>/api/v1/`          |
| `EFormidlingClientSettings:BaseUrl`   | `http://platform-proxy.runtime-platform-proxy.svc.cluster.local/eformidling/api/`       |
| `AppSettings:OpenIdWellKnownEndpoint` | Unchanged, the platform itself: it is public, and the JWT cookie handler requires HTTPS |

## Which app sent a request

Linkerd's proxy in front of the platform proxy sets `l5d-client-id` to the caller's mTLS identity,
`<service account>.<namespace>.serviceaccount.identity.linkerd.cluster.local`, and removes any value the caller sent.

- Only callers in `default`, the apps' namespace, are apps.
- The app is the Helm release of the one Deployment in `default` that runs as the caller's service account. Helm sets
  the release annotation, and an app's values cannot. The proxy does not rely on how service accounts are named, so an
  app on a service account of its own, such as one for workload identity, is identified too.
- Every pod that runs as the account must belong to that Deployment, through its ReplicaSet.
- Otherwise the caller is not identified: when no Deployment or more than one runs as the account, when another pod
  runs as it, such as a Job's, or when the Deployment is not one of the service owner's apps. An app that names another
  app's account, in `serviceAccountName` or in any other workload, makes neither app identified rather than getting the
  other's key.
- More than one `l5d-client-id` value means Linkerd did not handle the request, and the caller is not identified.

The proxy forwards only requests from an identified app. Every other request gets `403` and reaches nobody.

Linkerd sets `l5d-client-id` only on connections it handles as HTTP. A connection it cannot read as HTTP, such as one
whose first packet is three bytes, reaches the proxy unread, with whatever header the client wrote. Without a Linkerd
`Server` for the port, one app gets another's key that way (reproduced in kind with Linkerd edge-26.8.4). So
[linkerd.yaml](infra/kustomize/base/linkerd.yaml) declares the port as HTTP and authorizes only its HTTPRoute, for mTLS
identities in `default`. Linkerd refuses any other connection to the port.

Meshed clients connect to Linkerd's inbound port, 4143, so the [NetworkPolicy](infra/kustomize/base/networkpolicy.yaml)
limits which namespaces may connect at all, and Linkerd's policy which port they may use.

## Subscription keys

Each app's key is a Secret in the proxy's namespace. The proxy reads only Secrets in its own namespace, never the
apps'. It does not care who writes them: the deploy pipeline now, the runtime operator later
([altinn-platform#4506](https://github.com/Altinn/altinn-platform/issues/4506)).

```yaml
apiVersion: v1
kind: Secret
metadata:
  namespace: runtime-platform-proxy
  name: ttd-my-app # the app's Helm release, <org>-<app>
  labels:
    altinn.studio/platform-proxy: subscription-key
type: Opaque
stringData:
  subscription-key: <the primary key of the APIM subscription <org>-<app>>
```

A new or rotated key applies within seconds, without a restart. The key the proxy has for an app replaces any key the
app sent. Without a Secret, the proxy passes on a key the app sent, as v8 apps send their own, and answers `503` to a
request that has none.

## What each API gets

The proxy forwards only to these APIs, by the first segment of the path, and adds what the app libraries add today.
A token the app sent is kept.

| API                                             | Subscription key | Token in                      |
| ----------------------------------------------- | ---------------- | ----------------------------- |
| `storage`, `register`, `profile`                | Yes              | `PlatformAccessToken`         |
| `authentication`, `authorization`, `events`     | Yes              | `PlatformAccessToken`         |
| `correspondence`                                | Yes              | `PlatformAccessToken`         |
| `accessmanagement`, except `/api/v1/app/`       | Yes              | `PlatformAccessToken`         |
| `accessmanagement/api/v1/app/`, `notifications` | No               | `PlatformAccessToken`         |
| `eformidling`                                   | Yes              | `AltinnIntegrationPointToken` |

A path with a segment of dots only, a backslash, `%` or `;` after decoding, or a control character gets `404`, so that a
request cannot reach another API with this one's credentials. A request to switch protocols gets `400`.

## Running it

- The proxy signs with the certificate apps mount from the `accesstoken` Secret in `default`. It reads the Secret
  through the Kubernetes API, since a pod cannot mount another namespace's Secrets.
- It is ready once it can sign, has listed the app Deployments and the keys, and has connected to the platform, so a
  pod that cannot reach the platform gets no requests.
- Port 5041 serves the probes and `/health/platform`, which the runtime gateway calls for the runtime cluster's health.
  It forwards nothing, so the gateway, which may reach only that port, never gets a signed request.
- Spans and metrics name only the API a request is for, such as `/storage/*`, never its path or query, which can hold
  a national identity number. The app is on spans only, since a cluster can run a thousand apps.
- The [token](internal/accesstoken) must match what `Altinn.Common.AccessTokenClient` issues, since the platform finds
  the signing key by its key ID. The tests do not check it against .NET, so check that after changing the token.

`make check` runs the checks.
