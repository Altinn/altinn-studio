using System.Reflection;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// The registry of known scenarios and its step in the upgrade. Each scenario is tested on its own.
/// </summary>
public sealed class KnownScenariosTests
{
    private const string Id = "csharp.knownScenarios";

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
            types = ex.Types;
        }

        var scenarios = types
            .OfType<Type>()
            .Where(static type =>
                type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IKnownScenario))
            )
            .Select(static type => type.FullName)
            .Order(StringComparer.Ordinal);
        var registered = KnownScenarios
            .All.Select(static scenario => scenario.GetType().FullName)
            .Order(StringComparer.Ordinal);
        Assert.NotEmpty(scenarios);
        Assert.Equal(scenarios, registered);
    }

    [Fact]
    public async Task WithoutTheV8Compilation_SkipsKnownScenarios()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="8.12.7" />
                    <PackageReference Include="Altinn.App.Core" Version="8.12.7" />
                  </ItemGroup>
                </Project>
                """
            );
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null);

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var skipped = Assert.Single(step.Findings);
        Assert.Equal("csharp.rewrite.scenariosNotChecked", skipped.Code);
        Assert.Equal(FindingKind.Unchanged, skipped.Kind);
        Assert.Equal("Not checked without the app's v8 compilation", skipped.Message);
    }

    [Fact]
    public async Task WithTheV8CompilationAndNoMatches_CompletesCleanly()
    {
        var app = TestApp.Empty().WithFile("App/logic/Empty.cs", "namespace Altinn.App { public class Empty { } }");
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, TestProject.Referencing());

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Empty(step.ChangedFiles);
    }
}
