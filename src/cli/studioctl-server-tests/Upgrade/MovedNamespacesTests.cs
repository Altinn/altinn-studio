using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class MovedNamespacesTests
{
    private const string Id = "csharp.test";
    private static readonly CSharpFiles _code = new("App/**/*.cs");

    private static MovedNamespaces Moved(params (string, string)[] moved) => new(Id, "Test", _code, moved);

    [Fact]
    public async Task PointsTheDirectiveAtTheNewNamespaceAndLeavesTheRestOfTheFileAsWritten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Analyser.cs",
                """
                using System;
                using Altinn.App.Core.Features.FileAnalyzis; // the analysers
                using  Altinn.App.Core.Features.FileAnalyzis.Sub;

                namespace App.Logic
                {
                    using Altinn.App.Core.Features.FileAnalyzis;

                    // Altinn.App.Core.Features.FileAnalyzis in a comment stays.
                    public class Analyser : Altinn.App.Core.Features.FileAnalyzis.IFileAnalyser { }
                }
                """
            )
            .WithFile("App/Program.cs", "using System;\n");

        var run = await UpgradeRun.Of(
            app,
            Moved(("Altinn.App.Core.Features.FileAnalyzis", "Altinn.App.Core.Features.FileAnalysis"))
        );

        Assert.Equal(
            """
            using System;
            using Altinn.App.Core.Features.FileAnalysis; // the analysers
            using  Altinn.App.Core.Features.FileAnalyzis.Sub;

            namespace App.Logic
            {
                using Altinn.App.Core.Features.FileAnalysis;

                // Altinn.App.Core.Features.FileAnalyzis in a comment stays.
                public class Analyser : Altinn.App.Core.Features.FileAnalyzis.IFileAnalyser { }
            }
            """,
            run.Text("App/logic/Analyser.cs")
        );
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["App/logic/Analyser.cs"], step.ChangedFiles.Select(path => path.Value));
        var finding = Assert.Single(step.Findings);
        Assert.Equal(("csharp.rewrite.moveNamespace", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(2, finding.Evidence[0].Line);
    }

    [Fact]
    public async Task AGlobalDirectiveMovesAlsoBesideAnOrdinaryOneForTheNewNamespace()
    {
        var app = TestApp.Empty().WithFile("App/Usings.cs", "global using Old.Space;\nusing New.Space;\n");

        var run = await UpgradeRun.Of(app, Moved(("Old.Space", "New.Space")));

        Assert.Equal("global using New.Space;\nusing New.Space;\n", run.Text("App/Usings.cs"));
    }

    [Fact]
    public async Task ADirectiveForTheNewNamespaceIsNotWrittenTwice()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "using Old.Space;\nusing New.Space;\nusing Old.Space;\n\nclass A { }\n")
            .WithFile("App/B.cs", "global using Old.Space;\nusing Old.Space;\n")
            .WithFile("App/C.cs", "global using New.Space;\nusing Old.Space;\n");

        var run = await UpgradeRun.Of(app, Moved(("Old.Space", "New.Space")));

        Assert.Equal("global using New.Space;\n", run.Text("App/C.cs"));
        Assert.Equal("using New.Space;\n\nclass A { }\n", run.Text("App/A.cs"));
        Assert.Equal("global using New.Space;\n", run.Text("App/B.cs"));
    }

    [Fact]
    public async Task SeveralNamespacesMoveInOneFile()
    {
        var app = TestApp.Empty().WithFile("App/A.cs", "using One;\nusing Two;\nusing Three;\n");

        var run = await UpgradeRun.Of(app, Moved(("One", "Uno"), ("Two", "Dos")));

        Assert.Equal("using Uno;\nusing Dos;\nusing Three;\n", run.Text("App/A.cs"));
        Assert.Equal(2, run.Step(Id).Findings.Count);
    }

    [Theory]
    [InlineData("using static Old.Space;\n")]
    [InlineData("using Alias = Old.Space;\n")]
    [InlineData("using Old.Space.Deeper;\n")]
    [InlineData("namespace Old.Space { }\n")]
    public async Task HasNothingToSayAboutCodeWithoutADirectiveForTheNamespace(string code)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile("App/A.cs", code), Moved(("Old.Space", "New.Space")));

        Assert.Equal(code, run.Text("App/A.cs"));
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task OnlyTheDeclaredFilesAreChanged()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/Program.cs", "using Microsoft.OpenApi.Models;\n")
            .WithFile("App/Other.cs", "using Microsoft.OpenApi.Models;\n")
            .WithFile("Tests/Program.cs", "using Microsoft.OpenApi.Models;\n");

        var run = await UpgradeRun.Of(
            app,
            new MovedNamespaces(Id, "Test", V8Code.Program, ("Microsoft.OpenApi.Models", "Microsoft.OpenApi"))
        );

        Assert.Equal("using Microsoft.OpenApi;\n", run.Text("App/Program.cs"));
        Assert.Equal("using Microsoft.OpenApi.Models;\n", run.Text("App/Other.cs"));
        Assert.Equal("using Microsoft.OpenApi.Models;\n", run.Text("Tests/Program.cs"));
    }

    private static Task<UpgradeRun> RunRegistered(TestApp app, string id)
    {
        var snapshot = V8App.WithoutProject(app);
        var migration = new V8ToV9Upgrade().Migrations().Single(m => m.Id == id);
        return UpgradeRun.Of(snapshot, new TestMigration("project.framework", m => m.Runs(_ => { })), migration);
    }

    [Fact]
    public async Task ServiceTaskNamespace_RewritesUsingAcrossAllSourceFiles()
    {
        const string oldNamespace = "Altinn.App.Core.Internal.Process.ProcessTasks.ServiceTasks";
        const string newNamespace = "Altinn.App.Core.Features.Process";
        var app = TestApp
            .Empty()
            .WithFile("App/logic/A.cs", $"using {oldNamespace};\npublic class A {{}}\n")
            .WithFile("App/services/B.cs", $"using {oldNamespace};\npublic class B {{}}\n");

        var run = await RunRegistered(app, "csharp.serviceTaskNamespace");

        Assert.Equal($"using {newNamespace};\npublic class A {{}}\n", run.Text("App/logic/A.cs"));
        Assert.Equal($"using {newNamespace};\npublic class B {{}}\n", run.Text("App/services/B.cs"));
    }

    [Theory]
    [InlineData("Altinn.Common.EFormidlingClient", "Altinn.App.Core.EFormidling.Interface")]
    [InlineData("Altinn.Common.EFormidlingClient.Configuration", "Altinn.App.Core.EFormidling.Configuration")]
    [InlineData("Altinn.Common.EFormidlingClient.Models", "Altinn.App.Core.EFormidling.Models")]
    [InlineData("Altinn.Common.EFormidlingClient.Models.SBD", "Altinn.App.Core.EFormidling.Models.SBD")]
    public async Task EFormidlingNamespaces_RewritesEachMovedNamespace(string oldNamespace, string newNamespace)
    {
        var app = TestApp
            .Empty()
            .WithFile("App/logic/EFormidlingReceivers.cs", $"using {oldNamespace};\npublic class R {{}}\n");

        var run = await RunRegistered(app, "csharp.eFormidlingClientNamespaces");

        var migrated = run.Text("App/logic/EFormidlingReceivers.cs");
        Assert.Contains($"using {newNamespace};", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain($"using {oldNamespace};", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFormidlingNamespaces_RewritesTheModelNamespacesIndependently()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/EFormidlingMetadata.cs",
                """
                using Altinn.Common.EFormidlingClient.Models;
                using Altinn.Common.EFormidlingClient.Models.SBD;
                public class M {}
                """
            );

        var run = await RunRegistered(app, "csharp.eFormidlingClientNamespaces");

        var migrated = run.Text("App/logic/EFormidlingMetadata.cs");
        Assert.Contains("using Altinn.App.Core.EFormidling.Models;", migrated, StringComparison.Ordinal);
        Assert.Contains("using Altinn.App.Core.EFormidling.Models.SBD;", migrated, StringComparison.Ordinal);
        Assert.DoesNotContain("Altinn.Common", migrated, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EFormidlingNamespaces_LeavesTheRemovedExtensionsNamespaceAlone()
    {
        const string code = """
            using Altinn.EFormidlingClient.Extensions;
            using Altinn.EFormidlingClient.Models;
            public class C {}
            """;
        var app = TestApp.Empty().WithFile("App/logic/Client.cs", code);

        var run = await RunRegistered(app, "csharp.eFormidlingClientNamespaces");

        Assert.Equal(code, run.Text("App/logic/Client.cs"));
        Assert.Empty(run.Step("csharp.eFormidlingClientNamespaces").Findings);
    }
}
