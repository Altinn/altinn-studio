# App contract

The contract between an app and the runtime it runs in, as ADR
[#18309](https://github.com/Altinn/altinn-studio/pull/18309) decides it. [app-contract.json](app-contract.json) is the
contract, and [app.schema.json](app.schema.json) validates `deployment/app.yaml`.

The app libraries, studioctl, the deploy pipeline and the runtime operator read these files when they are built or run,
and keep no copy. Each tests against [testdata/app-yaml](testdata/app-yaml).

Go code imports `altinn.studio/app-contract`, a module in this folder that embeds the files and reads `app.yaml`
as YAML 1.2. .NET code uses `AppContractFile` in
[Altinn.Studio.Common](../dotnet/Altinn.Studio.Common/src/AppContract/AppContractFile.cs).

[RuntimeVersionDecision](../dotnet/Altinn.Studio.Common/src/Domain/App/RuntimeVersionDecision.cs) decides an app's
runtime version from its files. Designer runs it when it creates a release, and the build records the result as an
image label, so the deploy never infers it.
