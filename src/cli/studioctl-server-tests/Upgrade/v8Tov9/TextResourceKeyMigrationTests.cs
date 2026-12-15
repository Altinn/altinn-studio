using System.Text;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

/// <summary>
/// Pins the v9 rename of app-overridable built-in text-resource keys: an override left under the old
/// key would silently stop applying after the upgrade.
/// </summary>
public sealed class TextResourceKeyMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task<MigrationResult> Migrate()
    {
        var plan = await TextResourceKeyMigration.Plan(_app.App, TestContext.Current.CancellationToken);
        UpgradeWorkspace.ApplyDirect(_app.Root, plan.Edits);
        return plan;
    }

    [Fact]
    public void RenameIds_EscapesReplacementAndCopiesUnchangedTokensPositionally()
    {
        const string source = """
            {"resources":[
              {"id":"a\u002eb", "value":"a.b"},
              /* "a.b" */ {"id":"a.b", "nested":{"id":"a.b"}},
              {"id": "z"},
            ]}
            """;
        const string expected = """
            {"resources":[
              {"id":"a\u002eb", "value":"a.b"},
              /* "a.b" */ {"id":"quoted\"key", "nested":{"id":"a.b"}},
              {"id": "x\\y"},
            ]}
            """;
        Assert.Same(source, TextResourceKeyMigration.RenameIds(source, ["a.b", null, null]));
        Assert.Equal(expected, TextResourceKeyMigration.RenameIds(source, [null, "quoted\"key", "x\\y"]));
        Assert.Throws<ArgumentException>(() => TextResourceKeyMigration.RenameIds(source, ["too few"]));
    }

    [Fact]
    public async Task AnEscapedOverrideAndALiteralValue_RenamesOnlyTheId()
    {
        const string file = "config/texts/resource.nb.json";
        const string before = """
            {"resources":[{"id":"MissingContent\u0054ype","value":"MissingContentType"}]}
            """;
        const string after = """
            {"resources":[{"id":"validation_errors.missing_content_type","value":"MissingContentType"}]}
            """;
        _app.Write(file, before);

        await Migrate();

        Assert.Equal(after, _app.Read(file));
    }

    [Fact]
    public async Task PlansEachIdOnceWithoutChangingTheOriginalBytes()
    {
        const string file = "config/texts/resource.nb.json";
        const string before = """
            { /* "pdfPreviewText" */
              "resources": [
                {"id":"pdfPreviewText", "value":"tekst"},
                {"id":"pdfPreviewText", "value":"æøå"},
                {"id":"PDFPreviewText", "value":"pdfPreviewText"},
              ],
            }
            """;
        static byte[] Encode(string text) =>
            [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"))];
        var source = Encode(before);
        _app.WriteBytes(file, source);

        var result = await TextResourceKeyMigration.Plan(_app.App, TestContext.Current.CancellationToken);

        Assert.Equal(source, _app.ReadBytes(file));
        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits));
        Assert.Equal(source, edit.Expected);
        Assert.Equal(
            Encode(
                before.Replace("\"id\":\"pdfPreviewText\"", "\"id\":\"pdf.preview_text\"", StringComparison.Ordinal)
            ),
            edit.Proposed
        );
        var finding = Assert.Single(result.Findings);
        Assert.Equal("texts.renamed", finding.Code);
        Assert.Equal(
            [
                UpgradeEvidence.File("App/" + file, 3, "pdfPreviewText"),
                UpgradeEvidence.File("App/" + file, 4, "pdfPreviewText"),
            ],
            finding.Evidence
        );
    }

    [Fact]
    public async Task ConflictsKeepBothLocationsAndDoNotBlockOtherKeysInTheSameFile()
    {
        const string file = "config/texts/resource.nb.json";
        const string before = """
            {"resources":[
              {"id":"pdfPreviewText","value":"first"},
              {"id":"pdf\u002epreview_text","value":"second"},
              {"id":"backend.xsd_validation","value":"third"}
            ]}
            """;
        _app.Write(file, before);

        var result = await Migrate();

        Assert.Equal(
            before.Replace("backend.xsd_validation", "validation_errors.xsd", StringComparison.Ordinal),
            _app.Read(file)
        );
        var conflict = Assert.Single(result.Findings, finding => finding.RequiresManualWork);
        Assert.Equal("texts.conflict", conflict.Code);
        Assert.Contains("both 'pdfPreviewText' and 'pdf.preview_text'", conflict.Message, StringComparison.Ordinal);
        Assert.Equal(
            [
                UpgradeEvidence.File("App/" + file, 2, "pdfPreviewText"),
                UpgradeEvidence.File("App/" + file, 3, "pdf.preview_text"),
            ],
            conflict.Evidence
        );
        var repeat = await Migrate();
        Assert.Empty(repeat.Edits);
        Assert.Equal(conflict.Evidence, Assert.Single(repeat.Findings).Evidence);
    }

    [Fact]
    public async Task ARequiredLabelCanBeRemovedLaterWithoutLosingTheRenamedOverride()
    {
        const string file = "config/texts/resource.en.json";
        const string before = """
            {"resources":[
              {"id":"form_filler.required_label", "value":"*"},
              {"id":"backend.pdf_default_file_name", "value":"Report"}
            ]}
            """;
        _app.Write(file, before);
        var first = await Migrate();
        var renamed = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(first.Edits));
        Assert.NotNull(renamed.AcceptsLaterRevision);

        await _app.ApplyAsync(RequiredIndicatorTextMigration.Plan(_app.App, TestContext.Current.CancellationToken));

        var later = _app.ReadBytes(file);
        Assert.True(renamed.AcceptsLaterRevision(later));
        Assert.False(renamed.AcceptsLaterRevision(Encoding.UTF8.GetBytes(before)));
        Assert.False(renamed.AcceptsLaterRevision("""{"resources":[]}"""u8));
        Assert.DoesNotContain("required_label", _app.Read(file), StringComparison.Ordinal);
        Assert.Contains("pdf.default_file_name", _app.Read(file), StringComparison.Ordinal);
        Assert.Contains("Report", _app.Read(file), StringComparison.Ordinal);
        Assert.Empty((await Migrate()).Edits);
        await _app.ApplyAsync(RequiredIndicatorTextMigration.Plan(_app.App, TestContext.Current.CancellationToken));
        Assert.Equal(later, _app.ReadBytes(file));
    }

    [Fact]
    public async Task InvalidUtf8AndDuplicateFieldsRequireCleanupButDoNotBlockAnotherLanguage()
    {
        const string file = "config/texts/resource.nb.json";
        const string duplicate = """{"resources":[{"id":"original","id":"pdfPreviewText"}]}""";
        _app.Write(file, duplicate);
        _app.WriteBytes("config/texts/resource.nn.json", [0xFF]);
        _app.Write("config/texts/resource.en.json", """{"resources":[{"id":"pdfPreviewText"}]}""");

        var result = await Migrate();

        Assert.Single(result.Edits);
        Assert.Equal(duplicate, _app.Read(file));
        Assert.Equal(
            ["texts.invalidDocument", "texts.invalidEncoding"],
            result
                .Findings.Where(finding => finding.RequiresManualWork)
                .Select(finding => finding.Code)
                .Order(StringComparer.Ordinal)
        );
        Assert.Null(await AppTextResources.ReadIds(_app.App, TestContext.Current.CancellationToken));
        Assert.Contains("pdf.preview_text", _app.Read("config/texts/resource.en.json"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancellationBeforeDiscoveryProducesNoPlan()
    {
        var cancelled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TextResourceKeyMigration.Plan(_app.App, cancelled)
        );
    }

    [Fact]
    public async Task RenamesOverriddenKeysInEveryResourceFile()
    {
        _app.Write(
            "config/texts/resource.nb.json",
            """
            {
              "language": "nb",
              "resources": [
                { "id": "appName", "value": "test" },
                { "id": "date_picker.min_date_exeeded", "value": "For tidlig" },
                { "id": "date_picker.max_date_exeeded", "value": "For sent" }
              ]
            }
            """
        );
        _app.Write(
            "config/texts/resource.en.json",
            """
            {
              "language": "en",
              "resources": [{ "id": "date_picker.min_date_exeeded", "value": "Too early" }]
            }
            """
        );

        await Migrate();

        var nb = _app.Read("config/texts/resource.nb.json");
        Assert.Contains("\"date_picker.min_date_exceeded\"", nb, StringComparison.Ordinal);
        Assert.Contains("\"date_picker.max_date_exceeded\"", nb, StringComparison.Ordinal);
        Assert.DoesNotContain("exeeded", nb, StringComparison.Ordinal);
        Assert.Contains("\"For tidlig\"", nb, StringComparison.Ordinal);
        Assert.Contains(
            "\"date_picker.min_date_exceeded\"",
            _app.Read("config/texts/resource.en.json"),
            StringComparison.Ordinal
        );
        using var _ = JsonDocument.Parse(nb);
    }

    [Theory]
    [InlineData("MissingContentType", "validation_errors.missing_content_type")]
    [InlineData("DataElementTooLarge", "validation_errors.file_too_large")]
    [InlineData("DataElementFileInfected", "validation_errors.file_infected")]
    [InlineData("DataElementFileScanPending", "validation_errors.file_scan_pending")]
    [InlineData("TooManyDataElementsOfType", "validation_errors.too_many_data_elements")]
    [InlineData("TooFewDataElementsOfType", "validation_errors.too_few_data_elements")]
    [InlineData("backend.validation_errors.required", "validation_errors.required")]
    [InlineData("backend.xsd_validation", "validation_errors.xsd")]
    [InlineData(
        "altinn.standard_validation.file_content_type_not_allowed",
        "validation_errors.file_content_type_not_allowed"
    )]
    [InlineData("backend.pdf_default_file_name", "pdf.default_file_name")]
    [InlineData("pdfPreviewText", "pdf.preview_text")]
    public async Task RenamesBuiltInTextKeys(string oldKey, string newKey)
    {
        _app.Write(
            "config/texts/resource.nb.json",
            $$"""
            {
              "language": "nb",
              "resources": [{ "id": "{{oldKey}}", "value": "Egen tekst" }]
            }
            """
        );

        await Migrate();

        var nb = _app.Read("config/texts/resource.nb.json");
        Assert.Contains($"\"{newKey}\"", nb, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"{oldKey}\"", nb, StringComparison.Ordinal);
        Assert.Contains("\"Egen tekst\"", nb, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsBothKeysAndAddsTodoWhenTheNewKeyIsAlreadyOverridden()
    {
        var content = """
            {
              "language": "nb",
              "resources": [
                { "id": "DataElementTooLarge", "value": "Gammel tekst" },
                { "id": "validation_errors.file_too_large", "value": "Ny tekst" }
              ]
            }
            """;
        _app.Write("config/texts/resource.nb.json", content);

        var result = await Migrate();

        Assert.Equal(content, _app.Read("config/texts/resource.nb.json"));
        Assert.True(result.RequiresManualFollowUp);
        Assert.Contains("'DataElementTooLarge'", Assert.Single(result.Messages).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeepsBothRequiredTextsWhenTheAppChangedTheFrontendTextToo()
    {
        // The backend and frontend required texts now share validation_errors.required.
        var content = """
            {
              "language": "nb",
              "resources": [
                { "id": "backend.validation_errors.required", "value": "Må fylles ut" },
                { "id": "validation_errors.required", "value": "Du må fylle ut feltet" }
              ]
            }
            """;
        _app.Write("config/texts/resource.nb.json", content);

        var result = await Migrate();

        Assert.Equal(content, _app.Read("config/texts/resource.nb.json"));
        Assert.Contains("'backend.validation_errors.required'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesAppsWithoutTheOverrideUntouched()
    {
        var content = """
            {
              "language": "nb",
              "resources": [{ "id": "date_picker.min_date_exceeded", "value": "Allerede migrert" }]
            }
            """;
        _app.Write("config/texts/resource.nb.json", content);

        await Migrate();

        Assert.Equal(content, _app.Read("config/texts/resource.nb.json"));
    }

    [Fact]
    public async Task MatchesResourcesAndIdPropertiesCaseInsensitivelyWhileKeepingValuesCaseSensitive()
    {
        const string file = "config/texts/resource.nb.json";
        const string before = """
            {
              "Language": "nb",
              "Resources": [
                { "Id": "backend.pdf_default_file_name", "Value": "Custom" },
                { "ID": "PDFPreviewText", "Value": "Unchanged" }
              ]
            }
            """;
        const string after = """
            {
              "Language": "nb",
              "Resources": [
                { "Id": "pdf.default_file_name", "Value": "Custom" },
                { "ID": "PDFPreviewText", "Value": "Unchanged" }
              ]
            }
            """;
        _app.Write(file, before);

        var result = await Migrate();

        Assert.Single(result.Edits);
        Assert.Equal(after, _app.Read(file));
        Assert.Empty((await Migrate()).Edits);
    }

    [Fact]
    public async Task RejectsRepeatedResourcesOrIdPropertiesWithDifferentCasing()
    {
        const string file = "config/texts/resource.nb.json";
        const string content = """{"Resources":[],"resources":[{"id":"pdfPreviewText"}]}""";
        _app.Write(file, content);

        var result = await Migrate();

        Assert.Empty(result.Edits);
        Assert.Equal(content, _app.Read(file));
        var finding = Assert.Single(result.Findings);
        Assert.Equal("texts.invalidDocument", finding.Code);
        Assert.True(finding.RequiresManualWork);
    }
}
