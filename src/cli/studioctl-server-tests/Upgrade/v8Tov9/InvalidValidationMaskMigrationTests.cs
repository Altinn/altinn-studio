using System.Text;
using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class InvalidValidationMaskMigrationTests : IDisposable
{
    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private async Task Migrate(string? folder = null)
    {
        var app = folder is null ? _app.App : UpgradeApp.Open(folder);
        var result = await InvalidValidationMaskMigration.Plan(app, TestContext.Current.CancellationToken);
        Assert.Equal(MigrationStatus.Completed, result.Status);
        UpgradeWorkspace.ApplyDirect(app.Root, result.Edits);
    }

    [Theory]
    [InlineData("showValidations")]
    [InlineData("validateOnSaveRow")]
    [InlineData("validation")]
    [InlineData("validationOnNavigation")]
    [InlineData("validateOnNext")]
    [InlineData("validateOnPrevious")]
    [InlineData("validateOnForward")]
    [InlineData("validateOnBackward")]
    public async Task AddsInvalidToEachExplicitSchemaValidationList(string property)
    {
        var masks = new JsonArray("Schema", "Required");
        var value = property is "showValidations" or "validateOnSaveRow"
            ? (JsonNode)masks
            : new JsonObject { ["show"] = masks };
        var component = new JsonObject { [property] = value };
        var content = new JsonObject
        {
            ["data"] = new JsonObject { ["layout"] = new JsonArray(component) },
        }.ToJsonString();
        _app.Write("ui/book/layouts/page.json", content);

        await Migrate();

        var migrated = _app.Read("ui/book/layouts/page.json");
        Assert.Equal(content.Replace("\"Schema\"", "\"Schema\", \"Invalid\""), migrated);
        await Migrate();
        Assert.Equal(migrated, _app.Read("ui/book/layouts/page.json"));

        _app.Write("ui/book/layouts/page.json", content);
        var workspace = await LayoutMigrationWorkspace.Load(_app.App, TestContext.Current.CancellationToken);
        Assert.NotNull(workspace);
        Assert.Equal(1, InvalidValidationMaskMigration.Apply(workspace).Changes);
        Assert.Equal(0, InvalidValidationMaskMigration.Apply(workspace).Changes);
        UpgradeWorkspace.ApplyDirect(_app.Root, workspace.PlanEdits(TestContext.Current.CancellationToken));
        Assert.True(
            JsonNode.DeepEquals(JsonNode.Parse(migrated), JsonNode.Parse(_app.Read("ui/book/layouts/page.json")))
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MigratesNavigationSettingsForBothAppFolderShapes(bool appSubfolder)
    {
        const string content = """{"pages":{"validationOnNavigation":{"show":["Schema"]}}}""";
        _app.Write("ui/Task_1/Settings.json", content);
        var folder = appSubfolder ? _app.Root : Path.Combine(_app.Root, "App");

        await Migrate(folder);

        Assert.Equal(content.Replace("\"Schema\"", "\"Schema\", \"Invalid\""), _app.Read("ui/Task_1/Settings.json"));
    }

    [Fact]
    public async Task LeavesOtherListsAndAlreadyMigratedValidationListsUntouched()
    {
        const string content = """
            {"data":{"layout":[
              {"showValidations":["Schema","Invalid"]},
              {"showValidations":["All"]},
              {"validateOnSaveRow":[]},
              {"showValidations":["Component"]},
              {"options":["Schema"],"show":["Schema"],"title":"Schema"}
            ]}}
            """;
        _app.Write("ui/Task_1/layouts/page.json", content);
        _app.Write("ui/options.json", """{"showValidations":["Schema"]}""");

        await Migrate();

        Assert.Equal(content, _app.Read("ui/Task_1/layouts/page.json"));
        Assert.Equal("""{"showValidations":["Schema"]}""", _app.Read("ui/options.json"));
    }

    [Fact]
    public async Task PreservesBomCommentsUnicodeAndLineEndings()
    {
        const string content =
            "{\r\n\t// Validation\r\n\t\"title\": \"Bøker\",\r\n\t\"showValidations\": [\"Schema\",],\r\n}\r\n";
        _app.WriteBytes(
            "ui/book/layouts/page.json",
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(content)]
        );

        await Migrate();

        var expected = content.Replace("\"Schema\"", "\"Schema\", \"Invalid\"");
        Assert.Equal(
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(expected)],
            _app.ReadBytes("ui/book/layouts/page.json")
        );
    }

    [Fact]
    public async Task SkipsAppsWithoutUi() => await Migrate();

    [Fact]
    public async Task UpgradeRunsInvalidValidationMaskMigration()
    {
        _app.Write(
            "App.csproj",
            """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <ItemGroup>
                <PackageReference Include="Altinn.App.Api" Version="8.6.5" />
                <PackageReference Include="Altinn.App.Core" Version="8.6.5" />
              </ItemGroup>
            </Project>
            """
        );
        _app.Write("ui/Task_1/layouts/page.json", """{"data":{"layout":[{"showValidations":["Schema"]}]}}""");
        var report = new UpgradeReport();

        await OfflineUpgrade.Run(_app.Root, report);

        Assert.Contains(report.RenderedSteps, step => step.Name == "Invalid input validation lists");
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse("""{"data":{"layout":[{"showValidations":["Schema","Invalid"]}]}}"""),
                JsonNode.Parse(_app.Read("ui/Task_1/layouts/page.json"))
            )
        );
    }
}
