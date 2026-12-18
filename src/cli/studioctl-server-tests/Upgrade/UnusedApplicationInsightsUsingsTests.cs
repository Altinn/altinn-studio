using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using Microsoft.CodeAnalysis.CSharp;

namespace Studioctl.Tests.Upgrade;

public sealed class UnusedApplicationInsightsUsingsTests
{
    private const string Id = "csharp.unusedApplicationInsightsUsings";
    private const string Path = "App/logic/Handler.cs";

    // The SDK as v8 brought it to an app, and a type of the app library that a migration before this one renames.
    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Microsoft.ApplicationInsights",
                """
                namespace Microsoft.ApplicationInsights
                {
                    public class TelemetryClient { public void TrackEvent(string name) { } }
                    public static class Extensions { public static void Track(this string name) { } }
                }
                namespace Microsoft.ApplicationInsights.Extensibility { public interface ITelemetryInitializer { } }
                namespace Microsoft.ApplicationInsights.DataContracts { public class EventTelemetry { } }
                """
            ),
            ("Altinn.App.Core", "namespace Altinn.App.Core.Features { public class Old { } }")
        )
    );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled, params IMigration[] before) =>
        UpgradeRun.Of(
            V8App.Snapshot(app, compiled, () => _v8.Value),
            [.. before, new UnusedApplicationInsightsUsings()]
        );

    private static Evidence At(int line, string symbol, string path = Path) => new(AppPath.Parse(path), line, symbol);

    [Fact]
    public async Task RemovesTheDirectivesOfAFileThatUsesNothingOfTheSdkAndKeepsTheRest()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                using System;
                using Microsoft.ApplicationInsights;
                // Kept with the code below it.
                using global::Microsoft.ApplicationInsights.Extensibility; // the initializer
                using static Microsoft.ApplicationInsights.Extensions;

                namespace Altinn.App;

                public class Handler { public string Name => nameof(Handler); }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Equal(
            """
            using System;
            // Kept with the code below it.
            // the initializer

            namespace Altinn.App;

            public class Handler { public string Name => nameof(Handler); }
            """,
            run.Text(Path)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("v9.csharp.unusedApplicationInsightsUsings", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(
            [
                At(2, "using Microsoft.ApplicationInsights"),
                At(4, "using global::Microsoft.ApplicationInsights.Extensibility"),
                At(5, "using Microsoft.ApplicationInsights.Extensions"),
            ],
            finding.Evidence
        );
    }

    [Theory]
    [InlineData("public class C { TelemetryClient? client; }")]
    [InlineData("public class C { void Run() => \"name\".Track(); }")]
    [InlineData("public class C { object? e = new Microsoft.ApplicationInsights.DataContracts.EventTelemetry(); }")]
    [InlineData("public class C : Microsoft.ApplicationInsights.Extensibility.ITelemetryInitializer { }")]
    [InlineData("public class C { Missing? broken; }")]
    [InlineData("public class C {\n#if NEVER\n    TelemetryClient? client;\n#endif\n}")]
    public async Task KeepsTheDirectivesOfAFileThatUsesTheSdkOrThatTheCompilerCannotSpeakFor(string code)
    {
        var source = "using Microsoft.ApplicationInsights;\n\n" + code;

        var run = await Run(TestApp.Empty().WithFile(Path, source), compiled: true);

        Assert.Equal(source, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Theory]
    [InlineData("using TelemetryClient = Microsoft.ApplicationInsights.TelemetryClient;\n\npublic class C { }")]
    [InlineData("global using Microsoft.ApplicationInsights;")]
    public async Task KeepsAnAliasAndAGlobalUsingThatNameTheSdkForOtherCode(string code)
    {
        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: true);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task WithoutTheProjectNothingIsRemoved()
    {
        const string code = "using Microsoft.ApplicationInsights;\n\npublic class C { }";

        var run = await Run(TestApp.Empty().WithFile(Path, code), compiled: false);

        Assert.Equal(code, run.Text(Path));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task DecidesFromTheCodeBeforeTheUpgradeWhereAMigrationMovedANameV8DoesNotHave()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Path,
                """
                using Altinn.App.Core.Features;
                using Microsoft.ApplicationInsights;

                public class C { Old? value; }
                """
            );

        var run = await Run(app, compiled: true, new RenamingMigration("Old", "New"));

        Assert.Equal(
            """
            using Altinn.App.Core.Features;

            public class C { New? value; }
            """,
            run.Text(Path)
        );
        Assert.Single(run.Step(Id).Findings);
    }

    [Fact]
    public async Task TheRemovedApisReportOnlyTheSdkCodeThatIsLeft()
    {
        var app = TestApp
            .Empty()
            .WithFile(AppPaths.Project, """<Project Sdk="Microsoft.NET.Sdk.Web"></Project>""")
            .WithFile("App/logic/Unused.cs", "using Microsoft.ApplicationInsights;\n\npublic class Unused { }")
            .WithFile(Path, "using Microsoft.ApplicationInsights;\n\npublic class C { TelemetryClient? client; }");

        var run = await UpgradeRun.Of(
            V8App.Snapshot(app, compiled: true, () => _v8.Value),
            new UnusedApplicationInsightsUsings(),
            new RemovedApis(RemovedTelemetryApis.ApplicationInsights)
        );

        Assert.Equal("public class Unused { }", run.Text("App/logic/Unused.cs"));
        Assert.Equal(
            [At(1, "using Microsoft.ApplicationInsights"), At(3, "TelemetryClient")],
            Assert.Single(run.Step("csharp.removedApis").Findings).Evidence
        );
    }

    // Stands in for a migration before this one that moves a name of v8 to the name v9 has for it.
    private sealed class RenamingMigration(string from, string to) : IMigration
    {
        string IMigration.Id => "test.rename";
        public string Name => "Rename a type";

        public void Define(MigrationBuilder migration)
        {
            var code = migration.Edits(V8Code.Files);
            migration.Runs(run =>
            {
                foreach (var file in run.Open(code))
                    file.Replace(
                        SyntaxFactory.ParseCompilationUnit(
                            file.Root.ToFullString().Replace(from, to, StringComparison.Ordinal)
                        )
                    );
            });
        }
    }
}
