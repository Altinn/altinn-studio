using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Altinn.App.Core.Implementation;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Calculation;
using Altinn.App.Core.Tests.TestUtils;
using Altinn.Platform.Storage.Interface.Models;
using FluentAssertions;
using Moq;

namespace Altinn.App.Core.Tests.Implementation;

public class AppResourcesSITests
{
    private const string ApplicationMetadataJson = """
        {
            "id": "ttd/app",
            "org": "ttd",
            "dataTypes": [
                { "id": "main", "appLogic": { "classRef": "Model.Main" } }
            ]
        }
        """;

    private const string EmptyPage = """{ "data": { "layout": [] } }""";

    /// <summary>
    /// An app with <see cref="ApplicationMetadataJson"/> and the given files.
    /// </summary>
    private static TestApp App(params (string Path, string Contents)[] files) =>
        TestApp.Files([(AppFilesLoader.ApplicationMetadataPath, ApplicationMetadataJson), .. files]);

    private static AppResourcesSI CreateAppResources(TestApp app)
    {
        return new AppResourcesSI(app.Accessor());
    }

    [Fact]
    public void GetUiConfiguration_loads_folder_settings_and_global_settings()
    {
        AppResourcesSI appResources = CreateAppResources(
            App(
                ("ui/Task_1/Settings.json", """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""),
                ("ui/subform/Settings.json", """{ "defaultDataType": "main", "pages": { "order": ["sub1"] } }"""),
                ("ui/Settings.json", """{ "showProgress": true }"""),
                ("ui/Task_1/layouts/page1.json", EmptyPage),
                ("ui/subform/layouts/sub1.json", EmptyPage)
            )
        );

        UiConfiguration ui =
            appResources.GetUiConfiguration()
            ?? throw new InvalidOperationException("Expected UI configuration to be loaded");

        ui.Settings.Should().NotBeNull();
        ui.Settings!.ShowProgress.Should().BeTrue();
        ui.Folders.Keys.Should().BeEquivalentTo(["Task_1", "subform"]);
        ui.Folders["Task_1"].DefaultDataType.Should().Be("main");
    }

    [Fact]
    public void GetUiConfiguration_reads_the_required_indicator_style_for_the_app_and_each_task()
    {
        UiConfiguration ui =
            CreateAppResources(
                    App(
                        (
                            "ui/Task_1/Settings.json",
                            """{ "defaultDataType": "main", "pages": { "order": ["page1"], "requiredIndicatorStyle": "tag" } }"""
                        ),
                        (
                            "ui/Task_2/Settings.json",
                            """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""
                        ),
                        ("ui/Settings.json", """{ "requiredIndicatorStyle": "asterisk" }"""),
                        ("ui/Task_1/layouts/page1.json", EmptyPage),
                        ("ui/Task_2/layouts/page1.json", EmptyPage)
                    )
                )
                .GetUiConfiguration()
            ?? throw new InvalidOperationException("Expected UI configuration to be loaded");

        ui.Settings!.RequiredIndicatorStyle.Should().Be(RequiredIndicatorStyle.Asterisk);
        ui.Folders["Task_1"].Pages!.RequiredIndicatorStyle.Should().Be(RequiredIndicatorStyle.Tag);
        ui.Folders["Task_2"].Pages!.RequiredIndicatorStyle.Should().BeNull();
        JsonSerializer.Serialize(ui.Settings).Should().Contain("\"requiredIndicatorStyle\":\"asterisk\"");
    }

    [Fact]
    public void GetLayoutModelForFolder_returns_null_when_folder_does_not_exist()
    {
        AppResourcesSI appResources = CreateAppResources(
            App(
                ("ui/Task_1/Settings.json", """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""),
                ("ui/Task_1/layouts/page1.json", EmptyPage)
            )
        );

        var model = appResources.GetLayoutModelForFolder("Task_PDF_Auto");

        model.Should().BeNull();
    }

    [Fact]
    public void GetLayoutModelForFolder_reads_data_types_from_application_metadata()
    {
        AppResourcesSI appResources = CreateAppResources(
            App(
                ("ui/Task_1/Settings.json", """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""),
                ("ui/Task_1/layouts/page1.json", """{ "data": { "layout": [] } }""")
            )
        );

        var model = appResources.GetLayoutModelForFolder("Task_1");

        model.Should().NotBeNull();
        model!.DefaultDataTypeId.Should().Be("main");
        appResources.GetClassRefForLogicDataType("main").Should().Be("Model.Main");
        appResources.GetClassRefForLogicDataType("missing").Should().BeEmpty();
    }

    [Theory]
    [InlineData(
        """{ "defaultDataType": "added", "pages": { "order": ["page1"] } }""",
        "The defaultDataType 'added' is not a data type in config/applicationmetadata.json."
    )]
    [InlineData(
        """{ "defaultDataType": "Attachment", "pages": { "order": ["page1"] } }""",
        "The defaultDataType 'Attachment' is not a data type in config/applicationmetadata.json. Did you mean 'attachment'?"
    )]
    [InlineData(
        """{ "pages": { "order": ["page1"] } }""",
        "No defaultDataType is set. The pages need it for the bindings that name no dataType."
    )]
    public void App_files_are_rejected_when_the_default_data_type_is_missing_or_unknown(string settings, string error)
    {
        // Only config/applicationmetadata.json counts, not data types an app's own IAppMetadata adds: the file is what
        // Storage has registered
        var app = TestApp.Files(
            (
                "config/applicationmetadata.json",
                """{ "id": "ttd/app", "org": "ttd", "dataTypes": [{ "id": "attachment" }] }"""
            ),
            ("ui/Task_1/Settings.json", settings),
            ("ui/Task_1/layouts/page1.json", EmptyPage)
        );

        var exception = Assert.Throws<ApplicationConfigException>(() => app.Accessor());

        exception.Message.Should().Contain($"ui/Task_1/Settings.json: {error}");
    }

    [Fact]
    public void App_files_are_rejected_when_the_default_data_type_is_unknown_even_if_a_data_type_has_app_logic()
    {
        // A data type an app's own IAppMetadata adds does not count: the file is what Storage has registered. Falling
        // back to the data type with app logic would evaluate another data model than the frontend shows.
        var app = App(
            ("ui/Task_1/Settings.json", """{ "defaultDataType": "added", "pages": { "order": ["page1"] } }"""),
            ("ui/Task_1/layouts/page1.json", EmptyPage)
        );

        var exception = Assert.Throws<ApplicationConfigException>(() => app.Accessor());

        exception
            .Message.Should()
            .Contain(
                "ui/Task_1/Settings.json: The defaultDataType 'added' is not a data type in config/applicationmetadata.json."
            );
    }

    [Theory]
    [InlineData("Task_1", "[]")]
    [InlineData("CustomReceipt", """["page1"]""")]
    public void A_folder_without_pages_or_the_custom_receipt_needs_no_default_data_type(string folder, string order)
    {
        // The frontend shows nothing of the folder as a form: it shows the built-in receipt instead of a custom
        // receipt without a data type
        var appResources = CreateAppResources(
            App(
                ($"ui/{folder}/Settings.json", $$"""{ "pages": { "order": {{order}} } }"""),
                ($"ui/{folder}/layouts/page1.json", EmptyPage)
            )
        );

        appResources.GetLayoutModelForFolder(folder).Should().BeNull();
        appResources.GetUiConfiguration()!.Folders.Keys.Should().Equal(folder);
    }

    [Fact]
    public void GetLayoutModelForFolder_accepts_json_with_bom()
    {
        AppResourcesSI appResources = CreateAppResources(
            App()
                .With(
                    "ui/Task_1/Settings.json",
                    WithBom("""{ "defaultDataType": "main", "pages": { "order": ["page1"] } }""")
                )
                .With("ui/Task_1/layouts/page1.json", WithBom(EmptyPage))
        );

        var model = appResources.GetLayoutModelForFolder("Task_1");

        model.Should().NotBeNull();
    }

    [Fact]
    public async Task GetTexts_accepts_json_with_bom()
    {
        AppResourcesSI appResources = CreateAppResources(
            App()
                .With(
                    "config/texts/resource.es.json",
                    WithBom("""{ "language": "es", "resources": [{ "id": "some.id", "value": "Español" }] }""")
                )
        );

        TextResource? textResource = await appResources.GetTexts("ttd", "app", "es");

        textResource.Should().NotBeNull();
        textResource!.Resources.Should().ContainSingle(r => r.Id == "some.id" && r.Value == "Español");
    }

    [Fact]
    public void GetText_strips_bom()
    {
        AppResourcesSI appResources = CreateAppResources(
            App().With("config/texts/resource.es.json", WithBom("""{ "language": "es" }"""))
        );

        byte[] text = appResources.GetText("ttd", "app", "resource.es.json");

        using var document = System.Text.Json.JsonDocument.Parse(text.AsMemory());
        document.RootElement.GetProperty("language").GetString().Should().Be("es");
    }

    [Fact]
    public void GetCalculationConfig_deserializes_file_from_disk()
    {
        IAppResources appResources = GetAppResourcesForCalculation("default");

        CalculationConfig? actual = appResources.GetCalculationConfig("default");

        Assert.NotNull(actual);
        Assert.Equal(2, actual.Calculations.Count);
        Assert.Equal("skjema.calculated-fixed-value", actual.Calculations[0].Field);
        Assert.Equal("skjema.children[].total", actual.Calculations[1].Field);
        // The expression is a function call and must round-trip as such
        Assert.Equal(
            """["concat","Hello ",["dataModel","skjema.name"]]""",
            JsonSerializer.Serialize(actual.Calculations[0].Expression)
        );
    }

    [Fact]
    public void GetCalculationConfig_returns_null_when_file_is_missing()
    {
        IAppResources appResources = GetAppResourcesForCalculation("default");

        CalculationConfig? actual = appResources.GetCalculationConfig("does-not-exist");

        Assert.Null(actual);
    }

    [Fact]
    public void GetCalculationConfig_accepts_comments_in_file()
    {
        IAppResources appResources = GetAppResourcesForCalculation("comments");

        CalculationConfig? actual = appResources.GetCalculationConfig("comments");

        Assert.NotNull(actual);
        var calculation = Assert.Single(actual.Calculations);
        Assert.Equal("skjema.name", calculation.Field);
        Assert.Equal("\"fixed\"", JsonSerializer.Serialize(calculation.Expression));
    }

    [Fact]
    public void Loading_app_throws_on_invalid_calculation_json()
    {
        // The app files loader rejects invalid JSON before the app starts, so GetCalculationConfig never sees it
        var exception = Assert.Throws<ApplicationConfigException>(() => GetAppResourcesForCalculation("invalid"));

        Assert.Contains("models/invalid.calculation.json", exception.Message);
    }

    [Fact]
    public void Loading_app_throws_on_legacy_dictionary_format()
    {
        // Before the "calculations" property became a list it was an object keyed by field name.
        // The loader rejects such files before the app starts, and the message says how to convert them.
        var exception = Assert.Throws<ApplicationConfigException>(() => GetAppResourcesForCalculation("legacy"));

        Assert.Contains("models/legacy.calculation.json", exception.Message);
        Assert.Contains("v8 format", exception.Message);
        Assert.Contains("studioctl app upgrade v9", exception.Message);
    }

    [Fact]
    public void GetCalculationConfig_throws_on_legacy_dictionary_format_in_a_snapshot()
    {
        // A snapshot that did not go through the loader gets the same message from GetCalculationConfig
        var legacyFile = File.ReadAllBytes(
            Path.Join(
                PathUtils.GetCoreTestsPath(),
                "Implementation",
                "TestData",
                "Calculation",
                "legacy.calculation.json"
            )
        );
        var appFiles = new AppFilesAccessor(
            new AppFiles(
                applicationMetadata: Encoding.UTF8.GetBytes(ApplicationMetadataJson),
                models: ImmutableSortedDictionary.CreateRange(
                    StringComparer.Ordinal,
                    [KeyValuePair.Create("legacy", new AppModelFiles(calculationConfiguration: legacyFile))]
                )
            )
        );
        IAppResources appResources = new AppResourcesSI(appFiles);

        var exception = Assert.Throws<JsonException>(() => appResources.GetCalculationConfig("legacy"));

        Assert.StartsWith("models/legacy.calculation.json: ", exception.Message);
        Assert.Contains("v8 format", exception.Message);
        Assert.Contains("studioctl app upgrade v9", exception.Message);
    }

    [Theory]
    [InlineData("null-document")]
    [InlineData("null-calculations")]
    [InlineData("null-item")]
    [InlineData("null-field")]
    [InlineData("empty-field")]
    [InlineData("missing-expression")]
    [InlineData("null-expression")]
    public void Loading_app_throws_with_file_name_on_invalid_calculation_values(string dataTypeId)
    {
        // The app files loader rejects the file before the app starts, so GetCalculationConfig never sees it
        var exception = Assert.Throws<ApplicationConfigException>(() => GetAppResourcesForCalculation(dataTypeId));

        Assert.Contains($"models/{dataTypeId}.calculation.json: ", exception.Message);
    }

    /// <summary>
    /// Loads an app whose models folder holds <c>TestData/Calculation/{dataTypeId}.calculation.json</c>.
    /// </summary>
    private static IAppResources GetAppResourcesForCalculation(string dataTypeId)
    {
        var fileName = $"{dataTypeId}.calculation.json";
        var contents = File.ReadAllBytes(
            Path.Join(PathUtils.GetCoreTestsPath(), "Implementation", "TestData", "Calculation", fileName)
        );
        return CreateAppResources(App().With($"models/{fileName}", contents));
    }

    private static byte[] WithBom(string contents) => [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(contents)];
}
