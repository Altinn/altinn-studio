using System.Reflection;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9.KnownScenarios;

namespace Studioctl.Tests.Upgrade.v8Tov9.KnownScenarios;

/// <summary>
/// The registry of known scenarios and its step in the upgrade pipeline. The scenarios themselves are tested on their
/// own.
/// </summary>
public sealed class KnownScenarioMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    [Fact]
    public void TheRegistryHoldsEveryScenario_OnceEach()
    {
        Type?[] types;
        try
        {
            types = typeof(IKnownScenario).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // The test host cannot load every type of the server, such as those built on Microsoft.Build.
            types = ex.Types;
        }

        var scenarios = types
            .OfType<Type>()
            .Where(static type =>
                type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IKnownScenario))
            )
            .Select(static type => type.FullName)
            .Order(StringComparer.Ordinal);
        var registered = KnownScenarioMigration
            .All.Select(static scenario => scenario.GetType().FullName)
            .Order(StringComparer.Ordinal);
        Assert.NotEmpty(scenarios);
        Assert.Equal(scenarios, registered);
    }

    /// <summary>The run is offline and has no compilation of the app, so the step says it checked nothing.</summary>
    [Fact]
    public async Task WithoutTheV8Compilation_SkipsKnownScenarios()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.12.7" />
                <PackageReference Include="Altinn.App.Core" Version="8.12.7" />
              </ItemGroup>
            </Project>
            """
        );
        var report = new UpgradeReport();

        await OfflineUpgrade.Run(_app.Root, report);

        var skipped = Assert.Single(report.Findings, f => f.RuleId == "csharp.knownScenarios");
        Assert.Equal("csharp.rewrite.scenariosNotChecked", skipped.Code);
        Assert.Equal(UpgradeFindingKind.Unchanged, skipped.Kind);
    }
}
