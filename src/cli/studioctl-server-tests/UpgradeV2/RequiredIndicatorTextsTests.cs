using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

public sealed class RequiredIndicatorTextsTests
{
    private const string Id = "app.requiredIndicatorTexts";
    private const string Nb = "App/config/texts/resource.nb.json";
    private const string En = "App/config/texts/resource.en.json";

    [Fact]
    public async Task RemovesTheTextAndLeavesTheRestOfTheFileAsWritten()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Nb,
                """
                {
                  "language": "nb",
                  "resources": [
                    { "id": "app.title", "value": "Søknad" }, // the title
                    { "id": "form_filler.required_label", "value": "(må fylles ut)" },
                    { "id": "form_filler.required_description", "value": "Obligatoriske felt er merket" }
                  ]
                }
                """
            )
            .WithFile(En, """{"resources":[{"id":"form_filler.required_label","value":"(required)"}]}""");

        var run = await UpgradeRun.Of(app, new RequiredIndicatorTexts());

        Assert.Equal(
            """
            {
              "language": "nb",
              "resources": [
                { "id": "app.title", "value": "Søknad" }, // the title
                { "id": "form_filler.required_description", "value": "Obligatoriske felt er merket" }
              ]
            }
            """,
            run.Text(Nb)
        );
        Assert.Equal("""{"resources":[]}""", run.Text(En));
        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Equal(["texts.requiredLabelRemoved", "texts.requiredLabelRemoved"], step.Findings.Select(f => f.Code));
        Assert.Contains("'(required)'", step.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("'(må fylles ut)'", step.Findings[1].Message, StringComparison.Ordinal);
        Assert.Equal(5, step.Findings[1].Evidence[0].Line);
    }

    [Fact]
    public async Task HasNothingToSayAboutAnAppWithoutTheText()
    {
        const string texts = """{"resources":[{"id":"form_filler.required_description","value":"x"}]}""";

        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(Nb, texts), new RequiredIndicatorTexts());

        Assert.Equal(texts, run.Text(Nb));
        Assert.Empty(run.Step(Id).Findings);
        Assert.Equal("No text for form_filler.required_label", run.Step(Id).CleanMessage);
    }

    [Fact]
    public async Task BothTextMigrationsChangeOneFileInTheOrderTheyAreListed()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                Nb,
                """{"resources":[{"id":"pdfPreviewText","value":"a"},{"id":"form_filler.required_label","value":"b"}]}"""
            );

        var run = await UpgradeRun.Of(app, new TextResourceKeys(), new RequiredIndicatorTexts());

        Assert.Equal("""{"resources":[{"id":"pdf.preview_text","value":"a"}]}""", run.Text(Nb));
        var graph = MigrationGraph.Build([new TextResourceKeys(), new RequiredIndicatorTexts()]);
        Assert.Equal([new Wait(0, Required: false, FormsAppFiles.TextResources.Pattern)], graph.WaitsFor(1));
    }
}
