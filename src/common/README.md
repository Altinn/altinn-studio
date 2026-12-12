# Shared code

Code that several product areas share, grouped by stack. Code that only one area shares goes in that area's own
`common` directory, such as [src/Runtime/common](../Runtime/common/README.md).

It also has the Altinn Studio domain model, which every component uses for the concepts it shares with others, as the
[coding standards](../../docs/coding-standards.md#design) say.

- [dotnet/Altinn.Studio.Common](dotnet/Altinn.Studio.Common/Altinn.Studio.Common.csproj) has .NET hosting and
  assertion helpers. Designer, the gateway, the workflow engine and kubernetes-wrapper reference the project. The App
  backend compiles single source files from it into its own assembly.
- [Domain/App](dotnet/Altinn.Studio.Common/src/Domain/App) describes app files and checks their relationships.
  The app analyzer uses the `AltinnStudioCommonAppAnalysis` selection in [the shared source list](dotnet/Altinn.Studio.Common.Sources.props)
  to compile just the metadata and task definitions it needs.
- [Altinn.Studio.Common.AppEditing](dotnet/Altinn.Studio.Common.AppEditing) provides edits to supplied app documents.
  The caller decides which operations are appropriate and owns file access.
- [Altinn.Studio.Common.AppTesting](dotnet/Altinn.Studio.Common.AppTesting) supplies immutable repository files for tests.
  Each test host provides its own disk, compiler or in-memory adapter.
- [dotnet/Altinn.Studio.Common.Telemetry](dotnet/Altinn.Studio.Common.Telemetry/Altinn.Studio.Common.Telemetry.csproj)
  has the OpenTelemetry setup that .NET services share.
- [app-contract](app-contract/README.md) has the contract between an app and the runtime it runs in.
- [go](go/README.md) has the Go domain model and the OpenTelemetry setup that Go services share.
- [expression-tests](expression-tests/README.md) has the expression tests that both the App frontend and the App
  backend run.
- [ts](ts/README.md) has the TypeScript and React libraries for app forms.

The product areas build and ship separately, so a change here can break several of them. Build and test each
component that uses the code you change, including its container image, since a Dockerfile copies only the shared
paths it knows about.

Because the App backend compiles the .NET source files directly, they cannot rely on implicit or global usings from
the project. Build the App backend as well as the project when you change them.

A type compiled that way would become public API of the app library, which apps then depend on. So a type in the .NET
projects here is public only in its own project, and internal in any other assembly that compiles its source. Declare
a new type as the types beside it are declared.

A project compiles the source through [Altinn.Studio.Common.Sources.props](dotnet/Altinn.Studio.Common.Sources.props)
rather than naming files itself. Two assemblies that see each other's internals, as `Altinn.App.Api` sees those of
`Altinn.App.Core`, cannot both compile the same part.

Keep each package focused, with a small public surface and explicit dependencies. Use the project boundaries of each
stack rather than a general utilities package.
