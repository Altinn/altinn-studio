# Legacy PDF generator

The legacy PDF generator turns HTML into a PDF. It is version 1 of
[browserless](https://github.com/browserless/browserless), an image we do not build, which renders the HTML in headless
Chrome. Apps used it until [pdf3](../../Runtime/pdf3/README.md) replaced it.

Storage is the only caller left. Its
[on-demand endpoint](https://github.com/Altinn/altinn-storage/blob/main/src/Storage/Controllers/ContentOnDemandController.cs)
uses it to make PDFs of forms archived from Altinn 2. pdf3 cannot take over, because it renders a page from a URL and
Storage sends the HTML itself.

## DIS Core

The generator runs in the [platform cluster](../../../docs/infrastructure/environments.md#platform-cluster) today.
[`infra/core`](infra/core) holds its manifests for [DIS Core](../../../docs/infrastructure/environments.md#dis-core),
which it is moving to, as Storage is.
[`deploy-dis-core-legacy-pdf.yaml`](../../../.github/workflows/deploy-dis-core-legacy-pdf.yaml) publishes them as
`studio-legacy-pdf/syncroot` and deploys them to at22 only, where the move is tested first.

A [HelmRelease](infra/core/base/helm-release.yaml) installs the `pdf-generator` chart from
[altinn-studio-charts](https://github.com/Altinn/altinn-studio-charts/tree/main/charts/pdf-generator), which the runtime
clusters ran before pdf3. The chart's scaling and queue settings come from load tests of apps' PDFs there, not from
Storage's traffic.

Storage reaches it at `http://pdf-generator.product-studio-legacy-pdf.svc.cluster.local/pdf`. The
[Linkerd policy](infra/core/base/linkerd-policies.yaml) lets only Storage's namespace in.
