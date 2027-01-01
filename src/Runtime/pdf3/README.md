# pdf3

pdf3 generates PDFs for Altinn apps. A proxy distributes requests to workers, which render app pages in headless Chrome.

Each service owner's [runtime cluster](../../../docs/infrastructure/environments.md#runtime-clusters) runs a relay
that forwards PDF requests to DIS Core. Apps keep using the address in
[apps-config](../../../infra/runtime/apps-config/base/apps-runtime-common-env.yaml). The
[runtime routing configuration](../../../infra/runtime/syncroot/base/pdf.yaml) preserves that Service address.

[Local environments](../../cli/README.md#which-images-the-environment-runs) run the worker directly, without the proxy.
studioctl supplies its settings and selects the image.

## Pages and documents

`POST /pdf` makes the PDF of the page at `url`, or of a `document`, which says as JSON what is in the PDF. The
[printer](printer) lays it out, without the browser. The PDF is valid PDF/A-2a and PDF/UA-1. `appUrl` is the address of
the app that the document is from.

```json
{ "appUrl": "https://ttd.apps.altinn.no/ttd/my-app/", "document": { "language": "nb", "name": "My app", "blocks": [] } }
```

The worker keeps four [printers](internal/printer) running for ordinary documents, and one for those that are 1 MB or
more or that end an ordinary printer:

|          | At a time | Memory | Processor time |
| -------- | --------- | ------ | -------------- |
| Ordinary | 4         | 256 MB | 3 s            |
| Large    | 1         | 1.5 GB | 30 s           |

A document that ends its printer takes nothing else with it, and another printer takes its place. A large document always
gets a new one, since what the last one leaves behind takes room from the next. Documents wait in the
worker, which has room for 128 MB of them, and for 90 seconds at most.

Neither the proxy nor the relay changes these answers or tries the document again:

| Status | Meaning                                                              |
| ------ | -------------------------------------------------------------------- |
| 413    | The request is larger than 32 MB, or 64 kB when it is for a page     |
| 422    | The document can never be printed                                    |
| 424    | A picture is damaged, and may be whole when the app fetches it again |

The `detail` in the answer says why, with nothing of what the document says.

## DIS Core

The proxy and workers run as a shared service in every [DIS Core](../../../docs/infrastructure/environments.md#dis-core)
environment. Runtime clusters call it through the [relay](cmd/relay) with an [API key](docs/api-keys.md), and the
[HTTPRoute `pdf/pdf3`](infra/relay/base/httproute.yaml) routes all apps' PDF requests to the relay.
The [environment overlays](infra/relay) set its upstream URL. at24's relay calls tt02's DIS Core.

The DIS Core manifests live in [`infra/core`](infra/core). Tenant relay manifests live in
[`infra/relay`](infra/relay), and local-test manifests in [`infra/local`](infra/local).
[`deploy-runtime-pdf3.yaml`](../../../.github/workflows/deploy-runtime-pdf3.yaml) publishes both artifacts and builds
the proxy, relay and worker images.

The workers' [network policy](infra/core/base/network-policies.yaml) allows DNS only through CoreDNS. It is not
confirmed that DIS Core's pods use CoreDNS rather than AKS LocalDNS. If they do not, the workers cannot resolve names.

## DIS Edge

Relays call pdf3 at `https://studio.platform.<env>.altinn.cloud/pdf/v3/generate` on
[DIS Edge](../../../docs/infrastructure/environments.md#dis-edge), which forwards paths starting with `/pdf` to
the environment's DIS Core host, `pdf3.<env>.dis-core.altinn.cloud`. Edge's routes live in
[`infra/edge`](infra/edge), and
[`deploy-runtime-pdf3-edge.yaml`](../../../.github/workflows/deploy-runtime-pdf3-edge.yaml) publishes them as
`studio-pdf3/edge-syncroot`, tagged per environment. Edge's Flux applies the environment's folder.

## Development

The [Makefile](Makefile) defines the build and test commands. Tests require Docker or Podman.
Run `make test-e2e` after changing PDF generation. It leaves its Kind cluster running. `make stop` removes it.
Outside CI, integration tests update snapshots by default. Review those changes before committing.
