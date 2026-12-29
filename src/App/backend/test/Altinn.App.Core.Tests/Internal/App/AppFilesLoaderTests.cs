using System.Text;
using Altinn.App.Core.Internal.App;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class AppFilesLoaderTests : IDisposable
{
    private static readonly UTF8Encoding _utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    private readonly DirectoryInfo _appDir = Directory.CreateTempSubdirectory("AppFilesLoader-");

    public void Dispose() => _appDir.Delete(recursive: true);

    private AppFiles Load() => AppFilesLoader.Load(_appDir.FullName);

    private void WriteFile(string relativePath, string content, Encoding? encoding = null)
    {
        string path = Path.Join(_appDir.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private void WriteStandardApp()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""", _utf8WithBom);
        WriteFile("config/authorization/policy.xml", "<policy />");
        WriteFile("config/process/process.bpmn", "<process />");
        WriteFile("config/texts/resource.nb.json", """{ "language": "nb", "resources": [] }""", _utf8WithBom);
        WriteFile("config/texts/resource.nn.json", """{ "language": "nn", "resources": [] }""");
        WriteFile("config/texts/resource.en-GB.json", """{ "language": "en-GB", "resources": [] }""");
        WriteFile("config/texts/readme.txt", "not a text resource");
        WriteFile("config/assets.json", """{ "stylesheets": [], "scripts": [] }""");
        WriteFile("config/unrelated.json", "not json, but not an app file either");
        WriteFile("views/Home/Index.cshtml", "@page");
        WriteFile("wwwroot/custom-css/b.css", "body {}");
        WriteFile("wwwroot/custom-css/a.css", "html {}");
        WriteFile("wwwroot/custom-js/x.js", "console.log(1)");
        WriteFile("models/model.schema.json", """{ "type": "object" }""");
        WriteFile("models/model.xsd", "<schema />");
        WriteFile("models/model.validation.json", """{ "validations": [] }""");
        WriteFile("models/model.calculation.json", """{ "calculations": [] }""");
        WriteFile("models/model.v2.prefill.json", """{ "ER": {} }""");
        WriteFile("models/model.cs", "public class Model { }");
        WriteFile("options/kommuner.json", """[{ "value": "0301", "label": "Oslo" }]""");
        WriteFile("options/land.json", """[{ "value": "NO", "label": "Norge" }]""", _utf8WithBom);
        WriteFile("options/readme.txt", "not an option list");
        WriteFile("ui/Settings.json", """{ "showProgress": true }""");
        WriteFile("ui/footer.json", """{ "footer": [] }""");
        WriteFile("ui/b/Settings.json", """{ "pages": { "order": ["page1"] } }""");
        WriteFile("ui/b/layouts/page1.json", """{ "data": { "layout": [] } }""");
        WriteFile("ui/a/Settings.json", """{ "pages": { "order": ["page2", "page1"] } }""", _utf8WithBom);
        WriteFile("ui/a/layouts/page2.json", """{ "data": { "layout": [] } }""");
        WriteFile("ui/a/layouts/page1.json", """{ "data": { "layout": [] } }""");
        WriteFile("ui/a/layouts/notes.txt", "not a layout");
        WriteFile("ui/a/RuleHandler.js", "// not loaded");
        WriteFile("ui/empty/readme.txt", "a folder without settings or layouts");
    }

    [Fact]
    public void The_files_are_loaded_into_their_typed_place_without_bom()
    {
        WriteStandardApp();
        var files = Load();

        Assert.Equal("""{ "id": "ttd/app", "org": "ttd" }""", AsString(files.ApplicationMetadata));
        Assert.Equal("<policy />", AsString(files.XacmlPolicy));
        Assert.Equal("<process />", AsString(files.ProcessDefinition));
        Assert.Equal("""{ "stylesheets": [], "scripts": [] }""", AsString(files.FrontendAssets));

        Assert.Equal(["en-GB", "nb", "nn"], files.GetTextResourceLanguages());
        Assert.Equal("""{ "language": "nb", "resources": [] }""", AsString(files.GetTextResource("nb")));

        Assert.Null(files.GetModelFiles("missing"));
        var model = files.GetModelFiles("model")!;
        Assert.Equal("""{ "type": "object" }""", AsString(model.JsonSchema));
        Assert.Equal("<schema />", AsString(model.XsdSchema));
        Assert.Equal("""{ "validations": [] }""", AsString(model.ValidationConfiguration));
        Assert.Equal("""{ "calculations": [] }""", AsString(model.CalculationConfiguration));
        Assert.Null(model.Prefill);
        Assert.Equal("""{ "ER": {} }""", AsString(files.GetModelFiles("model.v2")!.Prefill));

        Assert.Equal(["kommuner", "land"], files.GetOptionIds());
        Assert.Equal("""[{ "value": "NO", "label": "Norge" }]""", AsString(files.GetOptions("land")));

        Assert.Equal("""{ "showProgress": true }""", AsString(files.Ui.Settings));
        Assert.Equal("""{ "footer": [] }""", AsString(files.Ui.Footer));
        Assert.Equal(["a", "b"], files.Ui.GetFolderIds());
        var folder = files.Ui.GetFolder("a")!;
        Assert.Equal("""{ "pages": { "order": ["page2", "page1"] } }""", AsString(folder.Settings));
        Assert.Equal(["page1", "page2"], folder.GetLayoutPages());
        Assert.Equal("""{ "data": { "layout": [] } }""", AsString(folder.GetLayout("page2")));

        Assert.Equal(["a.css", "b.css"], files.GetCustomCssFileNames());
        Assert.Equal(["x.js"], files.GetCustomJsFileNames());
        Assert.True(files.HasLegacyIndexPage);
    }

    [Fact]
    public void An_app_with_only_application_metadata_has_nothing_else()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        var files = Load();

        Assert.Empty(files.GetTextResourceLanguages());
        Assert.Null(files.GetModelFiles("model"));
        Assert.Empty(files.GetOptionIds());
        Assert.Empty(files.Ui.GetFolderIds());
        Assert.Null(files.Ui.Settings);
        Assert.Null(files.FrontendAssets);
        Assert.Empty(files.GetCustomCssFileNames());
        Assert.False(files.HasLegacyIndexPage);
        Assert.Throws<FileNotFoundException>(() => files.XacmlPolicy);
        var exception = Assert.Throws<ApplicationConfigException>(() => files.ProcessDefinition);
        Assert.Contains("process.bpmn", exception.Message);
    }

    [Fact]
    public void Loading_fails_without_the_application_metadata_file()
    {
        WriteFile("ui/Settings.json", "{}");

        var exception = Assert.Throws<ApplicationConfigException>(() => Load());

        Assert.Contains("config/applicationmetadata.json", exception.Message);
    }

    [Fact]
    public void Loading_reports_every_app_json_file_that_does_not_parse()
    {
        WriteStandardApp();
        WriteFile("ui/a/layouts/page1.json", """{ "data": { "layout": [ } }""");
        WriteFile("config/texts/resource.en.json", "{\n// accepted comment\n\"language\": invalid\n}");
        WriteFile("models/model.xsd", "<not-json-so-not-validated");

        var exception = Assert.Throws<ApplicationConfigException>(() => Load());

        Assert.Contains("config/texts/resource.en.json", exception.Message);
        Assert.Contains("LineNumber: 2", exception.Message);
        Assert.Contains("ui/a/layouts/page1.json", exception.Message);
        Assert.DoesNotContain("model.xsd", exception.Message);
        Assert.DoesNotContain("page2.json", exception.Message);
        // Only files the app reads are loaded, so an unrelated broken file does not stop the app
        Assert.DoesNotContain("unrelated.json", exception.Message);
        Assert.Equal(
            ["config/texts/resource.en.json", "ui/a/layouts/page1.json"],
            exception.Problems.Select(p => p.Path)
        );
        Assert.All(exception.Problems, p => Assert.Equal(LogLevel.Error, p.Level));
    }

    [Fact]
    public void Loading_reports_a_calculation_file_in_the_v8_format()
    {
        WriteStandardApp();
        WriteFile(
            "models/model.calculation.json",
            """{ "calculations": { "skjema.name": { "expression": "fixed" } } }"""
        );

        var exception = Assert.Throws<ApplicationConfigException>(() => Load());

        Assert.Contains(" - models/model.calculation.json: ", exception.Message);
        Assert.Contains("v8 format", exception.Message);
        Assert.Contains("studioctl app upgrade v9", exception.Message);
    }

    [Fact]
    public void Loading_reports_a_calculation_without_an_expression()
    {
        WriteStandardApp();
        WriteFile("models/model.calculation.json", """{ "calculations": [{ "field": "skjema.name" }] }""");

        var exception = Assert.Throws<ApplicationConfigException>(() => Load());

        Assert.Contains(" - models/model.calculation.json: ", exception.Message);
        Assert.Contains("expression", exception.Message);
    }

    [Fact]
    public void A_calculation_file_with_comments_and_trailing_commas_is_loaded()
    {
        WriteStandardApp();
        const string calculation = """
            {
                // The app file grammar allows comments and trailing commas
                "calculations": [
                    { "field": "skjema.name", "expression": "fixed", },
                ],
            }
            """;
        WriteFile("models/model.calculation.json", calculation);

        var files = Load();

        Assert.Equal(calculation, AsString(files.GetModelFiles("model")!.CalculationConfiguration));
    }

    // The scanner lists the folders and matches names ordinally, so wrongly cased names are not found even
    // on a case-insensitive file system, where a path lookup would have succeeded. Each casing gets its own
    // test (and temp directory) because such a file system keeps only one of two names that differ by case.
    [Fact]
    public void A_wrongly_cased_application_metadata_file_is_missing_on_every_operating_system()
    {
        WriteFile("config/ApplicationMetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");

        var exception = Assert.Throws<ApplicationConfigException>(() => Load());

        Assert.Contains("config/applicationmetadata.json", exception.Message);
    }

    [Fact]
    public void Names_are_matched_case_sensitively_on_every_operating_system()
    {
        WriteFile("config/applicationmetadata.json", """{ "id": "ttd/app", "org": "ttd" }""");
        WriteFile("ui/settings.json", "{}");
        WriteFile("Options/land.json", "[]");
        WriteFile("options/KOMMUNER.JSON", "[]");
        WriteFile("Models/model.schema.json", "{}");
        var files = Load();

        Assert.Null(files.Ui.Settings);
        Assert.Empty(files.GetOptionIds());
        Assert.Null(files.GetModelFiles("model"));
    }

    [Fact]
    public void Names_that_look_like_paths_are_just_missing_keys()
    {
        WriteStandardApp();
        var files = Load();

        Assert.Null(files.GetTextResource("../applicationmetadata"));
        Assert.Null(files.GetOptions("../config/applicationmetadata"));
        Assert.Null(files.Ui.GetFolder(".."));
        Assert.Null(files.Ui.GetFolder("a")!.GetLayout("../Settings"));
    }

    [Fact]
    public void A_scan_matches_the_snapshot_until_a_file_changes()
    {
        WriteStandardApp();
        var files = Load();

        Assert.True(files.IsLoadedFrom(AppFilesLoader.Scan(_appDir.FullName)));

        File.Delete(Path.Join(_appDir.FullName, "ui/a/layouts/page1.json"));
        Assert.False(files.IsLoadedFrom(AppFilesLoader.Scan(_appDir.FullName)));
    }

    [Fact]
    public void Loading_the_same_files_from_memory_gives_the_same_snapshot_as_from_the_folder()
    {
        WriteStandardApp();
        // Files in folders the scanner never lists are ignored in memory too
        WriteFile("ui/a/layouts/sub/page3.json", """{ "data": { "layout": [] } }""");
        WriteFile("wwwroot/custom-css/sub/c.css", "p {}");
        WriteFile("config/texts/old/resource.da.json", """{ "language": "da", "resources": [] }""");
        WriteFile("ui/a/b/Settings.json", "{}");
        WriteFile("models/sub/model2.schema.json", "{}");

        var fromDisk = Load();
        var fromMemory = AppFilesLoader.Load(ReadFolder());

        Assert.Equal(Describe(fromDisk), Describe(fromMemory));
    }

    [Fact]
    public void Loading_from_memory_reports_the_same_problems_as_from_the_folder()
    {
        WriteStandardApp();
        WriteFile("ui/a/layouts/page1.json", """{ "data": { "layout": [ } }""");
        WriteFile("options/land.json", "[");
        WriteFile("models/model.calculation.json", """{ "calculations": { "skjema.name": { "expression": "x" } } }""");
        File.Delete(Path.Join(_appDir.FullName, "config/applicationmetadata.json"));

        var fromDisk = Assert.Throws<ApplicationConfigException>(() => Load());
        var fromMemory = Assert.Throws<ApplicationConfigException>(() => AppFilesLoader.Load(ReadFolder()));

        Assert.Equal(fromDisk.Message, fromMemory.Message);
        Assert.Equal<AppFileDiagnostic>(fromDisk.Problems, fromMemory.Problems);
        Assert.Equal(
            [
                "config/applicationmetadata.json",
                "models/model.calculation.json",
                "options/land.json",
                "ui/a/layouts/page1.json",
            ],
            fromMemory.Problems.Select(p => p.Path)
        );
        // The calculation parser names the file in its own message, which is not repeated in the problem
        Assert.StartsWith("\"calculations\" is an object", fromMemory.Problems[1].Message);
    }

    [Theory]
    [InlineData("config/applicationmetadata.json", nameof(AppFileKind.ApplicationMetadata), "", "")]
    [InlineData("config/authorization/policy.xml", nameof(AppFileKind.XacmlPolicy), "", "")]
    [InlineData("config/process/process.bpmn", nameof(AppFileKind.ProcessDefinition), "", "")]
    [InlineData("config/assets.json", nameof(AppFileKind.FrontendAssets), "", "")]
    [InlineData("config/texts/resource.es.json", nameof(AppFileKind.TextResource), "es", "")]
    [InlineData("models/model.schema.json", nameof(AppFileKind.ModelJsonSchema), "model", "")]
    [InlineData("models/model.xsd", nameof(AppFileKind.ModelXsd), "model", "")]
    [InlineData("models/model.v2.prefill.json", nameof(AppFileKind.ModelPrefill), "model.v2", "")]
    [InlineData("models/model.validation.json", nameof(AppFileKind.ModelValidation), "model", "")]
    [InlineData("models/model.calculation.json", nameof(AppFileKind.ModelCalculation), "model", "")]
    [InlineData("options/land.json", nameof(AppFileKind.Options), "land", "")]
    [InlineData("ui/Settings.json", nameof(AppFileKind.UiSettings), "", "")]
    [InlineData("ui/footer.json", nameof(AppFileKind.Footer), "", "")]
    [InlineData("ui/Task_1/Settings.json", nameof(AppFileKind.UiFolderSettings), "Task_1", "")]
    [InlineData("ui/Task_1/layouts/page1.json", nameof(AppFileKind.Layout), "Task_1", "page1")]
    [InlineData("wwwroot/custom-css/a.css", nameof(AppFileKind.CustomCss), "a.css", "")]
    [InlineData("wwwroot/custom-js/x.js", nameof(AppFileKind.CustomJs), "x.js", "")]
    [InlineData("views/Home/Index.cshtml", nameof(AppFileKind.LegacyIndexPage), "", "")]
    public void Classify_names_the_kind_and_key_of_an_app_file(string path, string kind, string key, string page)
    {
        Assert.Equal((Enum.Parse<AppFileKind>(kind), key, page), AppFilesLoader.Classify(path));
    }

    [Theory]
    [InlineData("config/unrelated.json")]
    [InlineData("config/ApplicationMetadata.json")]
    [InlineData("config/texts/readme.txt")]
    [InlineData("config/texts/resource..json")]
    [InlineData("config/texts/old/resource.es.json")]
    [InlineData("models/model.cs")]
    [InlineData("models/.schema.json")]
    [InlineData("Models/model.schema.json")]
    [InlineData("options/readme.txt")]
    [InlineData("options/.json")]
    [InlineData("ui/settings.json")]
    [InlineData("ui/Task_1/RuleHandler.js")]
    [InlineData("ui/Task_1/layouts/notes.txt")]
    [InlineData("ui/Task_1/layouts/sub/page1.json")]
    [InlineData("ui//Settings.json")]
    [InlineData("wwwroot/custom-css/sub/a.css")]
    [InlineData("App/config/applicationmetadata.json")]
    [InlineData("")]
    public void Classify_ignores_files_the_app_does_not_read(string path)
    {
        Assert.Null(AppFilesLoader.Classify(path));
    }

    [Theory]
    [InlineData("/config/applicationmetadata.json")]
    [InlineData("config\\applicationmetadata.json")]
    [InlineData("config/./applicationmetadata.json")]
    [InlineData("ui/../config/applicationmetadata.json")]
    [InlineData("")]
    public void Loading_from_memory_refuses_a_path_that_is_not_relative_with_forward_slashes(string path)
    {
        Assert.Throws<ArgumentException>(() =>
            AppFilesLoader.Load([("config/applicationmetadata.json", "{}"u8.ToArray()), (path, "{}"u8.ToArray())])
        );
    }

    [Fact]
    public void Loading_from_memory_refuses_a_path_given_twice()
    {
        Assert.Throws<ArgumentException>(() =>
            AppFilesLoader.Load([
                ("config/applicationmetadata.json", "{}"u8.ToArray()),
                ("config/applicationmetadata.json", "{}"u8.ToArray()),
            ])
        );
    }

    /// <summary>
    /// Every file in the app folder, including the ones the app does not read, as the in-memory loader takes them.
    /// </summary>
    private List<(string Path, ReadOnlyMemory<byte> Contents)> ReadFolder() =>
        [
            .. _appDir
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Select(file =>
                    (
                        Path.GetRelativePath(_appDir.FullName, file.FullName).Replace('\\', '/'),
                        (ReadOnlyMemory<byte>)File.ReadAllBytes(file.FullName)
                    )
                ),
        ];

    /// <summary>
    /// Every file and name in a snapshot, one per line, so that two snapshots can be compared and a difference is
    /// easy to read. The stamps are left out: files in memory have no modification time.
    /// </summary>
    private static string Describe(AppFiles files)
    {
        var lines = new List<string>
        {
            $"applicationmetadata: {AsString(files.ApplicationMetadata)}",
            $"policy: {Try(() => AsString(files.XacmlPolicy))}",
            $"process: {Try(() => AsString(files.ProcessDefinition))}",
            $"assets: {AsString(files.FrontendAssets)}",
            $"legacy index page: {files.HasLegacyIndexPage}",
            $"css: {string.Join(", ", files.GetCustomCssFileNames())}",
            $"js: {string.Join(", ", files.GetCustomJsFileNames())}",
            $"ui settings: {AsString(files.Ui.Settings)}",
            $"footer: {AsString(files.Ui.Footer)}",
        };
        lines.AddRange(files.GetTextResourceLanguages().Select(l => $"text {l}: {AsString(files.GetTextResource(l))}"));
        lines.AddRange(files.GetOptionIds().Select(o => $"options {o}: {AsString(files.GetOptions(o))}"));
        foreach (var dataTypeId in new[] { "model", "model.v2", "model2", "missing" })
        {
            var model = files.GetModelFiles(dataTypeId);
            lines.Add(
                model is null
                    ? $"model {dataTypeId}: none"
                    : $"model {dataTypeId}: {AsString(model.JsonSchema)} | {AsString(model.XsdSchema)} | "
                        + $"{AsString(model.Prefill)} | {AsString(model.ValidationConfiguration)} | "
                        + $"{AsString(model.CalculationConfiguration)}"
            );
        }
        foreach (var folderId in files.Ui.GetFolderIds())
        {
            var folder = files.Ui.GetFolder(folderId)!;
            lines.Add($"ui {folderId} settings: {AsString(folder.Settings)}");
            lines.AddRange(
                folder.GetLayoutPages().Select(p => $"ui {folderId} layout {p}: {AsString(folder.GetLayout(p))}")
            );
        }

        return string.Join(Environment.NewLine, lines);

        static string? Try(Func<string?> read)
        {
            try
            {
                return read();
            }
            catch (Exception e)
            {
                return e.GetType().Name;
            }
        }
    }

    private static string? AsString(ReadOnlyMemory<byte>? bytes) =>
        bytes is { } value ? Encoding.UTF8.GetString(value.Span) : null;
}
