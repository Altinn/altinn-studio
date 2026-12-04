# App contract

The contract between an app and the runtime it runs in, as ADR
[#18309](https://github.com/Altinn/altinn-studio/pull/18309) decides it. [app-contract.json](app-contract.json) is the
contract, and [app.schema.json](app.schema.json) validates `deployment/app.yaml`.

The app libraries, studioctl, the deploy pipeline and the runtime operator read these files when they are built or run,
and keep no copy. Each tests against [testdata/app-yaml](testdata/app-yaml).

The build records each release's runtime version as an image label, so the deploy never infers it. The build pipeline
runs [Altinn.Studio.AppContract](../dotnet/Altinn.Studio.AppContract) for this:

```sh
dotnet run --project src/common/dotnet/Altinn.Studio.AppContract -- image-labels <app directory>
```
