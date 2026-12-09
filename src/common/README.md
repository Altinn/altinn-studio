# Shared code

Code that several product areas share, grouped by stack. Code that only one area shares goes in that area's own
`common` directory, such as [src/Runtime/common](../Runtime/common/README.md).

It also has the Altinn Studio domain model, which every component uses for the concepts it shares with others, as the
[coding standards](../../docs/coding-standards.md#design) say.

- [dotnet/Altinn.Studio.Common](dotnet/Altinn.Studio.Common/Altinn.Studio.Common.csproj) has .NET hosting and
  assertion helpers. Designer, the gateway, the workflow engine and kubernetes-wrapper reference the project. The App
  backend compiles single source files from it into its own assembly.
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

A type compiled that way would become public API of the app library, which apps then depend on. So a type in
`Altinn.Studio.Common` or `Altinn.Studio.Common.Telemetry` is public only in its own project, and internal in any
other assembly that compiles its source. Declare a public type this way:

```csharp
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
sealed class AppName
```

A project that compiles the source imports
[Altinn.Studio.Common.Sources.props](dotnet/Altinn.Studio.Common.Sources.props) and turns on the parts it needs,
rather than naming files itself:

```xml
<PropertyGroup>
  <AltinnStudioCommonDomain>true</AltinnStudioCommonDomain>
</PropertyGroup>
<Import Project="../../../../common/dotnet/Altinn.Studio.Common.Sources.props" />
```

Two assemblies that see each other's internals, as `Altinn.App.Api` sees those of `Altinn.App.Core`, cannot both
compile the same part.

The domain model must also compile in the App backend's analyzers, which are `netstandard2.0` with C# 12 and without
the `!` operator.
[Altinn.Studio.Common.NetStandard](dotnet/Altinn.Studio.Common.NetStandard/Altinn.Studio.Common.NetStandard.csproj)
compiles it the same way, so build that project when you change the domain model.

Keep each package focused, with a small public surface and explicit dependencies. Use the project boundaries of each
stack rather than a general utilities package.
