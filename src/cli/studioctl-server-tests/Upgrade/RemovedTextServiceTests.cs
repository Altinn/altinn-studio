using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.Upgrade;

public sealed class RemovedTextServiceTests
{
    private const string Id = "csharp.textService";

    private const string V9Library = """
        namespace Altinn.App.Core.Internal.App
        {
            public interface IAppResources
            {
                byte[] GetText(string org, string app, string textResource);
                System.Threading.Tasks.Task<object?> GetTexts(string org, string app, string language);
            }
        }

        namespace Altinn.App.Core.Internal.Texts
        {
            public interface ITextResource { }
        }
        """;

    private static readonly Lazy<CSharpProject> _v8 = new(() =>
        TestProject.Referencing(
            (
                "Altinn.App.Core",
                V9Library
                    + """

                    namespace Altinn.App.Core.Interface
                    {
                        public interface IAppResources { }
                    }

                    namespace Altinn.App.Core.Internal.Texts
                    {
                        public interface IText
                        {
                            System.Threading.Tasks.Task<object?> GetText(string org, string app, string language);
                        }
                    }
                    """
            )
        )
    );

    private static readonly Lazy<CSharpProject> _v9 = new(() =>
        TestProject.Referencing(("Altinn.App.Core", V9Library))
    );

    private static Task<UpgradeRun> Upgrade(params (string Path, string Code)[] files) =>
        Upgrade(compiled: false, files);

    private static Task<UpgradeRun> Upgrade(bool compiled, params (string Path, string Code)[] files)
    {
        var app = files.Aggregate(TestApp.Empty(), (current, file) => current.WithFile(file.Path, file.Code));
        return UpgradeRun.Of(V8App.Snapshot(app, compiled, () => _v8.Value), new RemovedTextService());
    }

    private static void AssertCompilesAgainstV9(UpgradeRun run, params string[] paths) =>
        UpgradedApp.AssertCompiles(run, _v9.Value.WithoutCode, paths);

    [Fact]
    public async Task GivesTheCodeAnIAppResourcesAndCallsGetTextsOnIt()
    {
        var run = await Upgrade(
            (
                "App/logic/Greeter.cs",
                """
                using Altinn.App.Core.Internal.Texts;

                public class Greeter
                {
                    private readonly IText _textService; // the texts

                    public Greeter(IText textService)
                    {
                        _textService = textService;
                    }

                    public async Task<TextResource?> Greet(string org, string app, string language) =>
                        await _textService.GetText(org, app, language);

                    public Task<TextResource?> Again(string org, string app) =>
                        this._textService.GetText(org,  app, "nb");
                }
                """
            )
        );

        Assert.Equal(
            """
            using Altinn.App.Core.Internal.App;
            using Altinn.App.Core.Internal.Texts;

            public class Greeter
            {
                private readonly IAppResources _textService; // the texts

                public Greeter(IAppResources textService)
                {
                    _textService = textService;
                }

                public async Task<TextResource?> Greet(string org, string app, string language) =>
                    await _textService.GetTexts(org, app, language);

                public Task<TextResource?> Again(string org, string app) =>
                    this._textService.GetTexts(org,  app, "nb");
            }
            """,
            run.Text("App/logic/Greeter.cs")
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.replaceTextService", FindingKind.Changed), (finding.Code, finding.Kind));
        Assert.Equal(5, finding.Evidence[0].Line);
    }

    [Fact]
    public async Task UsesTheNamespaceOfIAppResourcesWhereTheCodeHasIt()
    {
        var run = await Upgrade(
            ("App/Usings.cs", "global using Altinn.App.Core.Internal.App;\n"),
            (
                "App/A.cs",
                "using Altinn.App.Core.Internal.Texts;\r\n\r\nclass A(IText? text, Altinn.App.Core.Internal.Texts.IText other) { }\r\n"
            )
        );

        Assert.Equal(
            "using Altinn.App.Core.Internal.Texts;\r\n\r\nclass A(IAppResources? text, Altinn.App.Core.Internal.App.IAppResources other) { }\r\n",
            run.Text("App/A.cs")
        );
    }

    [Fact]
    public async Task LeavesGetTextOnAnythingNotDeclaredAsAnIText()
    {
        const string code = """
            using Altinn.App.Core.Internal.App;
            using Altinn.App.Core.Internal.Texts;

            public class Reader(IText texts, IAppResources resources)
            {
                private readonly IAppResources _texts = resources;

                public byte[] File(string org, string app, string name) => resources.GetText(org, app, name);

                public byte[] Shadowed(string org, string app, string name)
                {
                    IAppResources texts = resources;
                    return texts.GetText(org, app, name);
                }

                public object Unknown(string org, string app, string name)
                {
                    var other = texts;
                    return other.GetText(org, app, name);
                }

                public byte[] Field(string org, string app, string name) => this._texts.GetText(org, app, name);
            }
            """;

        var run = await Upgrade(("App/Reader.cs", code));

        Assert.Equal(
            code.Replace("(IText texts", "(IAppResources texts", StringComparison.Ordinal),
            run.Text("App/Reader.cs")
        );
    }

    [Theory]
    [InlineData("namespace Altinn.App.Core.Internal.Texts;\n\nclass A(IText text) { }\n", true)]
    [InlineData("namespace Altinn.App.Logic { using Altinn.App.Core.Internal.Texts; class A(IText text) { } }\n", true)]
    [InlineData("using Altinn.App.Services.Interface;\n\nclass A(IText text) { }\n", false)]
    [InlineData("using Altinn.App.Core.Internal.Texts;\n\ninterface IText { }\nclass A(IText text) { }\n", false)]
    [InlineData("using Altinn.App.Core.Internal;\n\nclass A(Texts.IText text) { }\n", false)]
    [InlineData("namespace Altinn.App.Core.Internal { class A(Texts.IText text) { } }\n", true)]
    public async Task ChangesAnITextOnlyWhereTheNameIsTheOneOfTheAppLibrary(string code, bool changed)
    {
        var run = await Upgrade(("App/A.cs", code));

        Assert.Equal(changed, run.Text("App/A.cs") != code);
        Assert.Equal(changed, run.Step(Id).ChangedFiles.Count == 1);
    }

    [Theory]
    [InlineData(
        "using Altinn.App.Core.Internal.Texts;\n\nclass FakeText : IText { }\nclass B(IText text) { }\n",
        "IText"
    )]
    [InlineData(
        "using Altinn.App.Core.Internal.Texts;\nusing Altinn.App.Core.Infrastructure.Clients.Storage;\n\nclass B(IText text, TextClient client) { }\n",
        "TextClient"
    )]
    public async Task LeavesAFileThatImplementsITextOrNamesTextClientToAPerson(string code, string symbol)
    {
        var run = await Upgrade(("App/A.cs", code));

        Assert.Equal(code, run.Text("App/A.cs"));
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("csharp.rewrite.portTextService", FindingKind.Manual), (finding.Code, finding.Kind));
        Assert.Equal(symbol, finding.Evidence[0].Symbol);
    }

    [Fact]
    public async Task AddsTheUsingDirectiveToAFileWithoutAny()
    {
        var run = await Upgrade(
            ("App/A.cs", "// A header\nnamespace Altinn.App.Core.Internal.Texts;\n\nclass A(IText text) { }\n")
        );

        Assert.Equal(
            "// A header\nusing Altinn.App.Core.Internal.App;\n\nnamespace Altinn.App.Core.Internal.Texts;\n\nclass A(IAppResources text) { }\n",
            run.Text("App/A.cs")
        );
    }

    [Fact]
    public async Task HasNothingToSayAboutCodeWithoutIText()
    {
        var run = await Upgrade(("App/A.cs", "public class Service { }\n"));

        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty(run.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task TheIAppResourcesOfV8DoesNotKeepTheNameFromStandingAlone()
    {
        var run = await Upgrade(
            compiled: true,
            (
                "App/A.cs",
                "using Altinn.App.Core.Interface;\nusing Altinn.App.Core.Internal.Texts;\n\nclass A(IText text) { }\n"
            )
        );

        Assert.Equal(
            "using Altinn.App.Core.Interface;\nusing Altinn.App.Core.Internal.App;\nusing Altinn.App.Core.Internal.Texts;\n\nclass A(IAppResources text) { }\n",
            run.Text("App/A.cs")
        );
    }

    [Fact]
    public async Task WithTheProjectRenamesGetTextOnAnInheritedMember()
    {
        var run = await Upgrade(
            compiled: true,
            (
                "App/logic/Base.cs",
                """
                using Altinn.App.Core.Internal.App;
                using Altinn.App.Core.Internal.Texts;

                public abstract class ReaderBase(IText texts, IAppResources resources)
                {
                    protected IText Texts => texts;
                    public IText PublicTexts => texts;
                    protected IAppResources Resources => resources;
                }
                """
            ),
            (
                "App/logic/Reader.cs",
                """
                using System.Threading.Tasks;
                using Altinn.App.Core.Internal.App;
                using Altinn.App.Core.Internal.Texts;

                public class Reader(IText texts, IAppResources resources) : ReaderBase(texts, resources)
                {
                    public async Task<object?> Read() => await Texts.GetText("org", "app", "nb");

                    public byte[] ReadFile() => Resources.GetText("org", "app", "file.json");
                }
                """
            ),
            (
                "App/logic/Child.cs",
                """
                using System.Threading.Tasks;

                public class Child(Reader reader)
                {
                    public Task<object?> Read() => reader.Read();
                }

                public class CallThroughBase
                {
                    public Task<object?> Read(ReaderBase reader) => reader.PublicTexts.GetText("org", "app", "nb");
                }
                """
            )
        );

        Assert.Contains(
            "protected IAppResources Texts => texts;",
            run.Text("App/logic/Base.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "await Texts.GetTexts(\"org\", \"app\", \"nb\")",
            run.Text("App/logic/Reader.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "Resources.GetText(\"org\", \"app\", \"file.json\")",
            run.Text("App/logic/Reader.cs"),
            StringComparison.Ordinal
        );
        Assert.Contains(
            "reader.PublicTexts.GetTexts(\"org\", \"app\", \"nb\")",
            run.Text("App/logic/Child.cs"),
            StringComparison.Ordinal
        );
        AssertCompilesAgainstV9(run, "App/logic/Base.cs", "App/logic/Reader.cs", "App/logic/Child.cs");
    }
}
