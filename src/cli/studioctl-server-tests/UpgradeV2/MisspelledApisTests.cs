using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class MisspelledApisTests
{
    private const string Id = "csharp.misspelledApis";

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                """
                namespace Altinn.App.Core.Models
                {
                    public readonly struct OrganisationNumber
                    {
                        public static OrganisationNumber Parse(string value) => default;
                    }
                }

                namespace Altinn.App.Core.Features.Maskinporten.Models
                {
                    public sealed class MaskinportenTokenRequest
                    {
                        public Altinn.App.Core.Models.OrganisationNumber Organisation { get; init; }
                    }
                }

                namespace Altinn.App.Core.Features.FileAnalysis
                {
                    public interface IFileAnalyser
                    {
                        string Id { get; }
                        System.Threading.Tasks.Task<FileAnalysisResult> Analyse(System.IO.Stream stream);
                    }

                    public sealed class FileAnalysisResult
                    {
                        public FileAnalysisResult(string analyserId) { AnalyserId = analyserId; }
                        public string AnalyserId { get; }
                    }
                }

                namespace Altinn.App.Core.Features.FileAnalyzis
                {
                    public interface IFileAnalyserFactory
                    {
                        System.Collections.Generic.IEnumerable<Altinn.App.Core.Features.FileAnalysis.IFileAnalyser> GetFileAnalysers(
                            System.Collections.Generic.IEnumerable<string> analyserIds);
                    }
                }
                """
            )
        )
    );

    private static Task<UpgradeRun> Run(TestApp app, bool compiled)
    {
        var snapshot = UpgradeRun.Snapshot(app);
        return UpgradeRun.Of(compiled ? snapshot.Given(V8Project.Value, _v8.Value) : snapshot, new MisspelledApis());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RenamesANameOnlyTheLibraryHasWhereverItIsWrittenAndNoString(bool compiled)
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/Program.cs",
                """
                using Altinn.App.Core.Features.FileAnalysis;
                using Altinn.App.Core.Features.FileAnalyzis;

                // IFileAnalyser stays in a comment
                builder.Services.AddTransient<IFileAnalyser, MyAnalyser>();
                builder.Services.AddTransient<Altinn.App.Core.Features.FileAnalyzis.IFileAnalyserFactory, Factory>();
                var route = "api/v1/lookup/organisation/IFileAnalyser";
                """
            )
            .WithFile(
                "App/models/Instantiation.cs",
                """
                using Altinn.App.Api.Models;

                public class MyInstantiation
                {
                    public InstansiationInstance Build() => new InstansiationInstance();
                }
                """
            );

        var run = await Run(app, compiled);

        Assert.Equal(
            """
            using Altinn.App.Core.Features.FileAnalysis;
            using Altinn.App.Core.Features.FileAnalyzis;

            // IFileAnalyser stays in a comment
            builder.Services.AddTransient<IFileAnalyzer, MyAnalyser>();
            builder.Services.AddTransient<Altinn.App.Core.Features.FileAnalysis.IFileAnalyzerFactory, Factory>();
            var route = "api/v1/lookup/organisation/IFileAnalyser";
            """,
            run.Text("App/Program.cs")
        );
        Assert.Contains(
            "public InstantiationInstance Build() => new InstantiationInstance();",
            run.Text("App/models/Instantiation.cs"),
            StringComparison.Ordinal
        );
        var findings = run.Step(Id).Findings;
        Assert.All(findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
        Assert.Equal(
            [
                ("IFileAnalyser", "App/Program.cs", 5),
                ("FileAnalyzis", "App/Program.cs", 6),
                ("IFileAnalyserFactory", "App/Program.cs", 6),
                ("InstansiationInstance", "App/models/Instantiation.cs", 5),
            ],
            findings
                .SelectMany(finding => finding.Evidence)
                .Select(evidence => (evidence.Symbol, evidence.Path.Value, evidence.Line))
                .Distinct()
                .OrderBy(found => found.Value, StringComparer.Ordinal)
                .ThenBy(found => found.Line)
                .ThenBy(found => found.Symbol, StringComparer.Ordinal)
        );
    }

    [Fact]
    public async Task WithoutTheProjectANameTheAppCouldHaveIsLeftAndAPersonIsTold()
    {
        const string code = """
            public class FormModel
            {
                public string? OrganisationNumber { get; set; }

                public string Describe(string organisationName)
                {
                    var analyserId = organisationName;
                    return analyserId + OrganisationNumber;
                }

                public string Use() => new Lookup().Find(organisationName: "x");
            }
            """;

        var run = await Run(TestApp.Empty().WithFile("App/models/FormModel.cs", code), compiled: false);

        Assert.Equal(code, run.Text("App/models/FormModel.cs"));
        var findings = run.Step(Id).Findings;
        Assert.All(
            findings,
            finding => Assert.Equal(("csharp.rewrite.checkSpelling", FindingKind.Warning), (finding.Code, finding.Kind))
        );
        Assert.Equal(
            [("OrganisationNumber", 3), ("OrganisationNumber", 8), ("organisationName", 11)],
            findings.SelectMany(finding => finding.Evidence).Select(evidence => (evidence.Symbol, evidence.Line))
        );
    }

    [Fact]
    public async Task WithTheProjectRenamesTheLibrarysNamesAndLeavesTheAppsOwn()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/TokenFactory.cs",
                """
                using Altinn.App.Core.Features.Maskinporten.Models;
                using Altinn.App.Core.Models;

                public class TokenFactory
                {
                    public MaskinportenTokenRequest Create() =>
                        new MaskinportenTokenRequest { Organisation = OrganisationNumber.Parse("991825827") };
                }
                """
            )
            .WithFile(
                "App/models/FormModel.cs",
                """
                public class FormModel
                {
                    public string OrganisationNumber { get; set; } = "";
                    public string Organisation { get; set; } = "";
                }

                public class ReadsForm
                {
                    public string Read(FormModel model) => model.Organisation + model.OrganisationNumber;
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Contains(
            "new MaskinportenTokenRequest { Organization = OrganizationNumber.Parse(\"991825827\") };",
            run.Text("App/logic/TokenFactory.cs"),
            StringComparison.Ordinal
        );
        Assert.Equal(app.ReadText("App/models/FormModel.cs"), run.Text("App/models/FormModel.cs"));
        Assert.All(run.Step(Id).Findings, finding => Assert.Equal(FindingKind.Changed, finding.Kind));
    }

    [Fact]
    public async Task WithTheProjectAnImplementationIsRenamedWithItsCallsInOtherFiles()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/Caller.cs",
                """
                using System.IO;
                using System.Threading.Tasks;

                public class Caller
                {
                    public async Task<string> Run(MyAnalyser analyser, Stream stream)
                    {
                        var result = await analyser.Analyse(stream);
                        return result.AnalyserId;
                    }
                }
                """
            )
            .WithFile(
                "App/logic/MyAnalyser.cs",
                """
                using System.IO;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.FileAnalysis;

                public class MyAnalyser : IFileAnalyser
                {
                    public string Id => "my";

                    public Task<FileAnalysisResult> Analyse(Stream stream) =>
                        Task.FromResult(new FileAnalysisResult(analyserId: "my"));
                }

                public class Explicit : IFileAnalyser
                {
                    public string Id => "explicit";

                    Task<FileAnalysisResult> IFileAnalyser.Analyse(Stream stream) => throw new System.NotSupportedException();
                }

                public class Unrelated
                {
                    public int Analyse(string analyserId) => analyserId.Length;
                    public int Use() => Analyse(analyserId: "x");
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Equal(
            """
            using System.IO;
            using System.Threading.Tasks;

            public class Caller
            {
                public async Task<string> Run(MyAnalyser analyser, Stream stream)
                {
                    var result = await analyser.Analyze(stream);
                    return result.AnalyzerId;
                }
            }
            """,
            run.Text("App/logic/Caller.cs")
        );
        Assert.Equal(
            """
            using System.IO;
            using System.Threading.Tasks;
            using Altinn.App.Core.Features.FileAnalysis;

            public class MyAnalyser : IFileAnalyzer
            {
                public string Id => "my";

                public Task<FileAnalysisResult> Analyze(Stream stream) =>
                    Task.FromResult(new FileAnalysisResult(analyzerId: "my"));
            }

            public class Explicit : IFileAnalyzer
            {
                public string Id => "explicit";

                Task<FileAnalysisResult> IFileAnalyzer.Analyze(Stream stream) => throw new System.NotSupportedException();
            }

            public class Unrelated
            {
                public int Analyse(string analyserId) => analyserId.Length;
                public int Use() => Analyse(analyserId: "x");
            }
            """,
            run.Text("App/logic/MyAnalyser.cs")
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APropertyOfTheAppWithANameOnlyTheLibraryHasIsLeft(bool compiled)
    {
        const string code = """
            public class FormModel
            {
                public string? OrganisationSystemUserId { get; set; }

                public string? Read() => OrganisationSystemUserId;
            }
            """;

        var run = await Run(TestApp.Empty().WithFile("App/models/FormModel.cs", code), compiled);

        Assert.Equal(code, run.Text("App/models/FormModel.cs"));
        var findings = run.Step(Id).Findings;
        if (compiled)
        {
            Assert.Empty(findings);
        }
        else
        {
            var finding = Assert.Single(findings);
            Assert.Equal(("csharp.rewrite.checkSpelling", FindingKind.Warning), (finding.Code, finding.Kind));
        }
    }

    [Fact]
    public async Task WithTheProjectACallInAFileAfterTheImplementationIsStillRenamed()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/logic/First.cs",
                """
                using System.IO;
                using System.Threading.Tasks;
                using Altinn.App.Core.Features.FileAnalysis;

                public class MyAnalyser : IFileAnalyser
                {
                    public string Id => "my";

                    public Task<FileAnalysisResult> Analyse(Stream stream) =>
                        Task.FromResult(new FileAnalysisResult("my"));
                }
                """
            )
            .WithFile(
                "App/logic/Second.cs",
                """
                using System.IO;
                using System.Threading.Tasks;

                public class Caller
                {
                    public async Task<string> Run(MyAnalyser analyser, Stream stream)
                    {
                        var result = await analyser.Analyse(stream);
                        return result.AnalyserId;
                    }
                }
                """
            );

        var run = await Run(app, compiled: true);

        Assert.Contains("analyser.Analyze(stream)", run.Text("App/logic/Second.cs"), StringComparison.Ordinal);
        Assert.Contains("result.AnalyzerId", run.Text("App/logic/Second.cs"), StringComparison.Ordinal);
    }
}
