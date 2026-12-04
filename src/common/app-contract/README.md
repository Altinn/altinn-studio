# The app contract

The contract between an app and the runtime it runs in, in a machine-readable form. The ADR on configuration and secrets
for apps, in [#18309](https://github.com/Altinn/altinn-studio/pull/18309), says why it looks like this.

- [app-contract.json](app-contract.json) is the contract file. [app-contract.schema.json](app-contract.schema.json)
  validates it.
- [app.schema.json](app.schema.json) validates `deployment/app.yaml`, the file in which an app tells the runtime what
  it needs.
- [testdata/app-yaml](testdata/app-yaml) has files that every reader of `deployment/app.yaml` has to accept or reject.

Each user reads these files when it is built or run, and keeps no copy of its own: the app libraries, studioctl, the
deploy pipeline, the Go renderer and the runtime operator. A change that adds a value adds it here and to its suppliers
together.

## The runtime version

The runtime gives each deploy the setup of its runtime version, which `runtimeVersions` lists. The build decides an
app's runtime version once per release, and records it as a label on the app's image, under the names in
`imageLabels`. The deploy reads the labels and never infers the version again. An image without a runtime version gets
the setup v8 apps have.

The build reads the app with the app model in
[Altinn.Studio.Common](../dotnet/Altinn.Studio.Common/src/Domain/App/RuntimeVersionDecision.cs):

| The app                                                                                                    | Runtime version              |
| ---------------------------------------------------------------------------------------------------------- | ---------------------------- |
| Sets `spec.runtimeVersion`, and its Altinn.App libraries implement it                                      | The one it sets              |
| Sets `spec.runtimeVersion`, and is not built on Altinn.App                                                 | The one it sets              |
| Sets nothing, and its Altinn.App version is in the range of one runtime version                            | That one                     |
| Sets nothing, and is on Altinn.App from before every range, or not built on Altinn.App, without `app.yaml` | None: the setup v8 apps have |
| Anything else, such as libraries newer than every range, or in the range of more than one                  | None, and the build stops    |

## Tools

[Altinn.Studio.AppContract](../dotnet/Altinn.Studio.AppContract) is the tool the build pipeline runs. It embeds the
contract file and `app.schema.json` when it is built.

```sh
cd src/common/dotnet
dotnet run --project Altinn.Studio.AppContract -- image-labels <app directory>
```

It prints the labels as `name=value` lines, and says on standard error what it read. It exits with 1 when the build
has to stop, such as for an invalid `deployment/app.yaml`, and says why.

## Tests

```sh
cd src/common/dotnet
dotnet test Altinn.Studio.AppContract.Tests       # the contract and its schemas
dotnet test Altinn.Studio.Common.Tests            # the runtime version decision
```
