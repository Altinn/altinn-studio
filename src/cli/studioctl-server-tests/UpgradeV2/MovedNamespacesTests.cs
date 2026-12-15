using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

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
    public async Task ADirectiveForTheNewNamespaceIsNotWrittenTwice()
    {
        var app = TestApp
            .Empty()
            .WithFile("App/A.cs", "using Old.Space;\nusing New.Space;\nusing Old.Space;\n\nclass A { }\n")
            .WithFile("App/B.cs", "global using Old.Space;\nusing Old.Space;\n");

        var run = await UpgradeRun.Of(app, Moved(("Old.Space", "New.Space")));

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
            new MovedNamespaces(Id, "Test", FormsAppFiles.Program, ("Microsoft.OpenApi.Models", "Microsoft.OpenApi"))
        );

        Assert.Equal("using Microsoft.OpenApi;\n", run.Text("App/Program.cs"));
        Assert.Equal("using Microsoft.OpenApi.Models;\n", run.Text("App/Other.cs"));
        Assert.Equal("using Microsoft.OpenApi.Models;\n", run.Text("Tests/Program.cs"));
    }
}
