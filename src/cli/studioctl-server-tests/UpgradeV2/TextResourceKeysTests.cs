using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class TextResourceKeysTests
{
    private const string Id = "app.textResourceKeys";
    private const string Nb = "App/config/texts/resource.nb.json";
    private const string En = "App/config/texts/resource.en.json";

    [Fact]
    public async Task MovesATextToTheKeyV9LooksItUpByInEveryLanguage()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Nb,
                """
                {
                  "language": "nb",
                  "resources": [
                    { "id": "app.title", "value": "Søknad" },
                    // What the user sees when a file has the wrong type.
                    { "id": "MissingContentType", "value": "MissingContentType" },
                    { "id": "pdfPreviewText", "value": "Forhåndsvisning" }
                  ]
                }
                """
            )
            .WithFile(En, """{"resources":[{"id":"pdfPreviewText","value":"Preview"}]}""");

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal(
            """
            {
              "language": "nb",
              "resources": [
                { "id": "app.title", "value": "Søknad" },
                // What the user sees when a file has the wrong type.
                { "id": "validation_errors.missing_content_type", "value": "MissingContentType" },
                { "id": "pdf.preview_text", "value": "Forhåndsvisning" }
              ]
            }
            """,
            run.Text(Nb)
        );
        Assert.Equal("""{"resources":[{"id":"pdf.preview_text","value":"Preview"}]}""", run.Text(En));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal([En, Nb], step.ChangedFiles.Select(path => path.Value));
        Assert.All(
            step.Findings,
            finding => Assert.Equal(("texts.renamed", FindingKind.Changed), (finding.Code, finding.Kind))
        );
        Assert.Equal([6, 7], step.Findings[1].Evidence.Select(where => where.Line));
    }

    [Theory]
    [MemberData(nameof(Renamed))]
    public async Task KnowsEachRenamedKey(string v8, string v9)
    {
        var app = TestApp.Empty().WithFile(Nb, $$"""{"resources":[{"id":"{{v8}}","value":"text"}]}""");

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal($$"""{"resources":[{"id":"{{v9}}","value":"text"}]}""", run.Text(Nb));
    }

    public static TheoryData<string, string> Renamed => new(TextKeys.Renamed);

    [Fact]
    public async Task AKeyWrittenWithAnEscapeIsTheSameKey()
    {
        var app = TestApp.Empty().WithFile(Nb, """{"Resources":[{"ID":"pdfPreviewText","value":"pdfPreviewText"}]}""");

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal("""{"Resources":[{"ID":"pdf.preview_text","value":"pdfPreviewText"}]}""", run.Text(Nb));
    }

    [Fact]
    public async Task ALanguageWithATextUnderBothKeysIsLeftToAPersonAndItsOtherKeysAreMoved()
    {
        const string both = """{"id":"pdfPreviewText","value":"old"},{"id":"pdf.preview_text","value":"new"}""";
        var app = TestApp
            .Empty()
            .WithFile(Nb, $$"""{"resources":[{{both}},{"id":"backend.xsd_validation","value":"x"}]}""")
            .WithFile(En, """{"resources":[{"id":"pdfPreviewText","value":"Preview"}]}""");

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal($$"""{"resources":[{{both}},{"id":"validation_errors.xsd","value":"x"}]}""", run.Text(Nb));
        Assert.Equal("""{"resources":[{"id":"pdf.preview_text","value":"Preview"}]}""", run.Text(En));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Manual, step.Status);
        var conflict = Assert.Single(step.Findings, finding => finding.Kind == FindingKind.Manual);
        Assert.Equal("texts.conflict", conflict.Code);
        Assert.Contains(Nb, conflict.Message, StringComparison.Ordinal);
        Assert.Equal(2, conflict.Evidence.Count);
    }

    [Fact]
    public async Task ATextResourceThatDoesNotParseIsLeftAsItIs()
    {
        const string texts = """{"resources":[{"id":7},{"id":"pdfPreviewText","value":7},{"id":"pdfPreviewText"}]}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Nb, texts), new TextResourceKeys());

        Assert.Equal(
            """{"resources":[{"id":7},{"id":"pdfPreviewText","value":7},{"id":"pdf.preview_text"}]}""",
            run.Text(Nb)
        );
        Assert.Equal(StepStatus.Completed, run.Step(Id).Status);
    }

    [Theory]
    [InlineData("""{"resources":[{"id":"app.title","value":"pdfPreviewText"}]}""")]
    [InlineData("""{"resources":[{"id":"pdf.preview_text","value":"Preview"}]}""")]
    [InlineData("""{"language":"nb"}""")]
    public async Task HasNothingToSayAboutAnAppWithoutTextsForTheRenamedKeys(string texts)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Nb, texts), new TextResourceKeys());

        Assert.Equal(texts, run.Text(Nb));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Empty((await UpgradeRun.Of(TestApp.Empty(), new TextResourceKeys())).Step(Id).Findings);
    }

    [Fact]
    public async Task AnEscapedKeyRenamesOnlyTheId()
    {
        var app = TestApp
            .Empty()
            .WithFile(Nb, """{"resources":[{"id":"MissingContent\u0054ype","value":"MissingContentType"}]}""");

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal(
            """{"resources":[{"id":"validation_errors.missing_content_type","value":"MissingContentType"}]}""",
            run.Text(Nb)
        );
    }

    [Fact]
    public async Task RenamesEveryOccurrenceOfAKeyWhileKeepingKeyValuesCaseSensitive()
    {
        const string before = """
            { /* "pdfPreviewText" */
              "resources": [
                {"id":"pdfPreviewText", "value":"tekst"},
                {"id":"pdfPreviewText", "value":"æøå"},
                {"id":"PDFPreviewText", "value":"pdfPreviewText"},
              ],
            }
            """;
        var app = TestApp.Empty().WithFile(Nb, before);

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal(
            before.Replace("\"id\":\"pdfPreviewText\"", "\"id\":\"pdf.preview_text\"", StringComparison.Ordinal),
            run.Text(Nb)
        );
        var finding = Assert.Single(run.Step(Id).Findings);
        Assert.Equal([3, 4], finding.Evidence.Select(where => where.Line));
    }

    [Fact]
    public async Task AnEscapedTargetKeyStillCountsAsAConflict()
    {
        const string before = """
            {"resources":[
              {"id":"pdfPreviewText","value":"first"},
              {"id":"pdf\u002epreview_text","value":"second"}
            ]}
            """;
        var app = TestApp.Empty().WithFile(Nb, before);

        var run = await UpgradeRun.Of(app, new TextResourceKeys());

        Assert.Equal(before, run.Text(Nb));
        var conflict = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("texts.conflict", FindingKind.Manual), (conflict.Code, conflict.Kind));
        Assert.Equal([2, 3], conflict.Evidence.Select(where => where.Line));
    }

    [Fact]
    public async Task ADuplicateIdEntryIsLeftToTheCheckWhileOtherLanguagesStillMigrate()
    {
        const string duplicate = """{"resources":[{"id":"original","id":"pdfPreviewText"}]}""";
        var app = TestApp.Empty().WithFile(Nb, duplicate).WithFile(En, """{"resources":[{"id":"pdfPreviewText"}]}""");

        var run = await UpgradeRun.Of(app, new TextResources(), new TextResourceKeys());

        Assert.Equal(duplicate, run.Text(Nb));
        Assert.Equal("""{"resources":[{"id":"pdf.preview_text"}]}""", run.Text(En));
        Assert.Equal("file.unreadablePart", Assert.Single(run.Step("app.textResources").Findings).Code);
    }

    [Fact]
    public async Task InvalidUtf8OrRepeatedResourcesBlocksTheMigration()
    {
        var invalidUtf8 = TestApp
            .Empty()
            .WithFile("App/config/texts/resource.nn.json", [0xFF])
            .WithFile(En, """{"resources":[{"id":"pdfPreviewText"}]}""");
        var utf8Run = await UpgradeRun.Of(invalidUtf8, new TextResourceKeys());
        Assert.Equal("file.unreadable", Assert.Single(utf8Run.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, utf8Run.Step(Id).Status);
        Assert.Equal("""{"resources":[{"id":"pdfPreviewText"}]}""", utf8Run.Text(En));

        const string repeated = """{"Resources":[],"resources":[{"id":"pdfPreviewText"}]}""";
        var repeatedRun = await UpgradeRun.Of(TestApp.Empty().WithFile(Nb, repeated), new TextResourceKeys());
        Assert.Equal("file.unreadablePart", Assert.Single(repeatedRun.Step("app.read").Findings).Code);
        Assert.Equal(StepStatus.Blocked, repeatedRun.Step(Id).Status);
        Assert.Equal(repeated, repeatedRun.Text(Nb));
    }
}
