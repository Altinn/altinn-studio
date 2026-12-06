# App contract

The contract between an app and the runtime it runs in, as ADR
[#18309](https://github.com/Altinn/altinn-studio/pull/18309) decides it.

[app-contract.json](app-contract.json) has what is read before a release's runtime version is known. Each file in
[runtime-versions](runtime-versions) has what the runtime gives a deploy of that version. A released version's file
only gains entries, since a change that breaks apps makes a new version.

The domain model reads the files, but loads none: a host passes them in.

- .NET: a host imports [app-contract.props](app-contract.props), which embeds the files, and reads them with
  `AppContractResources.Read`. The model in [Altinn.Studio.Common](../dotnet/Altinn.Studio.Common/src/Domain/App)
  reads them strictly, and reads `deployment/app.yaml` into an `AppSpec`.
- Go: a host passes the files from `altinn.studio/app-contract`, the module in this folder, to `ParseContract` in
  [altinn.studio/common/domain/app](../go/domain/app).

Designer records the app spec on the release's image as JSON, and Go code reads it there with `ParseAppSpec`. Neither
the deploy nor the runtime reads `deployment/app.yaml`. Image labels use reverse domain order, as
`studio.altinn.maskinporten.scopes` does, where Kubernetes keys use `altinn.studio/`.

[testdata/app-yaml](testdata/app-yaml) is the specification of `deployment/app.yaml`. A valid file has beside it the
JSON that Designer records, and an invalid file lists its problems in `# expect:` lines. The .NET tests read every file,
and the Go tests decode every JSON file.
