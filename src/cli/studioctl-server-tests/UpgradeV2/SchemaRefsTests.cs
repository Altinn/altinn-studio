using System.Text;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using NuGet.Versioning;

namespace Studioctl.Tests.UpgradeV2;

public sealed class SchemaRefsTests
{
    private const string Id = "app.schemaRefs";
    private const string Version = "9.0.0";
    private const string AppDist = $"https://altinn.studio/designer/app-dist/{Version}/schemas/json";
    private const string Toolkit = "https://altinncdn.no/toolkits/altinn-app-frontend/4";
    private const string Bom = "\uFEFF";

    private static PublishedPackages DefaultPackages =>
        new([
            new PublishedPackage("Altinn.App.Api", [new PublishedVersion(NuGetVersion.Parse(Version), [])]),
            new PublishedPackage("Altinn.App.Core", [new PublishedVersion(NuGetVersion.Parse(Version), [])]),
        ]);

    private static Task<UpgradeRun> Run(TestApp app, PublishedPackages? packages = null, bool useDefault = true) =>
        UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V9Packages.Value, useDefault ? packages ?? DefaultPackages : packages),
            new SchemaRefs()
        );

    private static string Schema(string url) => $$"""{ "$schema": "{{url}}", "pages": {} }""";

    [Fact]
    public async Task WithoutTargetVersion_WarnsAndLeavesFilesUnchanged()
    {
        const string json = """{"$schema":"https://altinncdn.no/schemas/json/layout/layout.schema.v1.json"}""";
        const string path = "App/ui/layouts/page.json";
        var app = TestApp.Empty().WithFile(path, json);

        var missing = await Run(app, packages: null, useDefault: false);

        var warning = Assert.Single(missing.Step(Id).Findings);
        Assert.Equal(("schema.noVersion", FindingKind.Warning), (warning.Code, warning.Kind));
        Assert.Empty(missing.Step(Id).ChangedFiles);
        Assert.Equal(json, missing.Text(path));

        var noShared = await Run(app, packages: new PublishedPackages([]), useDefault: false);
        Assert.Equal("schema.noVersion", Assert.Single(noShared.Step(Id).Findings).Code);
        Assert.Empty(noShared.Step(Id).ChangedFiles);
    }

    [Fact]
    public async Task UpdatesEveryFormOfAltinnCdnReference()
    {
        var files = new Dictionary<string, (string Before, string After)>
        {
            ["App/ui/layouts/page.json"] = (
                $"{Toolkit}/schemas/json/layout/layout.schema.v1.json",
                $"{AppDist}/layout/layout.schema.v1.json"
            ),
            ["App/config/texts/resource.nb.json"] = (
                "https://altinncdn.no/toolkits/altinn-app-frontend/4.25.1/schemas/json/text-resources/text-resources.schema.v1.json",
                $"{AppDist}/text-resources/text-resources.schema.v1.json"
            ),
            ["App/ui/Task_1/Settings.json"] = (
                "https://altinncdn.no/schemas/json/layout/layoutSettings.schema.v1.json",
                $"{AppDist}/layout/layoutSettings.schema.v1.json"
            ),
        };
        var app = TestApp.Empty();
        foreach (var (path, (before, _)) in files)
            app = app.WithFile(path, Schema(before));

        var run = await Run(app);

        foreach (var (path, (_, after)) in files)
            Assert.Equal(Schema(after), run.Text(path));
        Assert.Equal(3, run.Step(Id).ChangedFiles.Count);
        var change = Assert.Single(run.Step(Id).Findings);
        Assert.Equal(("schema.updated", FindingKind.Changed), (change.Code, change.Kind));
        Assert.Contains(SchemaRefs.AppDistUrl(Version), change.Message, StringComparison.Ordinal);
        Assert.Equal(3, change.Evidence.Count);
    }

    [Fact]
    public async Task ChangesOnlyTheRootSchemaValue()
    {
        const string path = "App/ui/form/layouts/page.json";
        var app = TestApp
            .Empty()
            .WithFile(
                path,
                $$"""
                {
                  // A comment the app accepts
                  "data": {
                    "$schema": "{{Toolkit}}/schemas/json/layout/layout.schema.v1.json",
                    "layout": [],
                  },
                  "$schema" :  "{{Toolkit}}/schemas/json/layout/layout.schema.v1.json"
                }
                """
            );

        var run = await Run(app);

        Assert.Equal(
            $$"""
            {
              // A comment the app accepts
              "data": {
                "$schema": "{{Toolkit}}/schemas/json/layout/layout.schema.v1.json",
                "layout": [],
              },
              "$schema" :  "{{AppDist}}/layout/layout.schema.v1.json"
            }
            """,
            run.Text(path)
        );
    }

    [Fact]
    public async Task PreservesByteOrderMark()
    {
        const string path = "App/ui/footer.json";
        var app = TestApp
            .Empty()
            .WithFile(
                path,
                Encoding.UTF8.GetBytes(Bom + Schema($"{Toolkit}/schemas/json/layout/footer.schema.v1.json"))
            );

        var run = await Run(app);

        var bytes = run.Result.Find(AppPath.Parse(path))?.Content.Bytes.ToArray() ?? [];
        Assert.Equal(Bom + Schema($"{AppDist}/layout/footer.schema.v1.json"), Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task WarnsAboutReferencesItCannotUpdate()
    {
        var unpublished = Schema($"{Toolkit}/schemas/json/layout/layout-sets.schema.v1.json");
        const string unreadable = """{ "$schema" "https://altinncdn.no/schemas/json/layout/footer.schema.v1.json" }""";
        var app = TestApp
            .Empty()
            .WithFile("App/ui/layout-sets.json", unpublished)
            .WithFile("App/ui/footer.json", unreadable)
            .WithFile(
                "App/ui/form/Settings.json",
                Schema($"{Toolkit}/schemas/json/layout/layoutSettings.schema.v1.json")
            );

        var run = await Run(app);

        Assert.Equal(unpublished, run.Text("App/ui/layout-sets.json"));
        Assert.Equal(unreadable, run.Text("App/ui/footer.json"));
        Assert.Equal(Schema($"{AppDist}/layout/layoutSettings.schema.v1.json"), run.Text("App/ui/form/Settings.json"));
        Assert.Single(run.Step(Id).ChangedFiles);

        var warnings = run.Step(Id).Findings.Where(f => f.Kind == FindingKind.Warning).ToList();
        Assert.Collection(
            warnings,
            warning =>
            {
                Assert.Equal("schema.unreadable", warning.Code);
                Assert.Contains("Could not read App/ui/footer.json", warning.Message, StringComparison.Ordinal);
            },
            warning =>
            {
                Assert.Equal("schema.unpublished", warning.Code);
                Assert.Contains(
                    "layout-sets.schema.v1.json unchanged in App/ui/layout-sets.json",
                    warning.Message,
                    StringComparison.Ordinal
                );
            }
        );
    }

    [Fact]
    public async Task LeavesOtherFilesAloneWithoutMessages()
    {
        var legacy = Schema($"{Toolkit}/schemas/json/layout/layout.schema.v1.json");
        var files = new Dictionary<string, string>
        {
            ["App/models/model.schema.json"] = Schema("https://json-schema.org/draft/2020-12/schema"),
            ["App/models/model.prefill.json"] = Schema(
                "https://altinncdn.no/schemas/json/prefill/prefill.schema.v1.json"
            ),
            ["App/wwwroot/testData.json"] = Schema(
                "https://altinncdn.no/schemas/json/test-users/test-users.schema.v1.json"
            ),
            ["App/ui/form/layouts/page.json"] = Schema($"{AppDist}/layout/layout.schema.v1.json"),
            ["App/bin/Debug/net10.0/ui/form/layouts/page.json"] = legacy,
            ["App/wwwroot/broken.json"] = """{ "unfinished": """,
            ["App/options/countries.json"] = """[{"label":"Norway","value":"NO"}]""",
        };
        var app = TestApp.Empty();
        foreach (var (path, content) in files)
            app = app.WithFile(path, content);

        var run = await Run(app);

        foreach (var (path, content) in files)
            Assert.Equal(content, run.Text(path));
        Assert.Empty(run.Step(Id).ChangedFiles);
        Assert.Empty(run.Step(Id).Findings);
    }

    [Fact]
    public async Task RunsAfterEarlierJsonMigrations()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                AppPaths.Metadata,
                """
                {
                  "$schema": "https://altinncdn.no/schemas/json/application/application-metadata.schema.v1.json",
                  "id": "ttd/myapp",
                  "dataTypes": [
                    { "id": "model", "taskId": "Task_1" }
                  ]
                }
                """
            );

        var run = await UpgradeRun.Of(
            UpgradeRun.Snapshot(app).Given(V9Packages.Value, DefaultPackages),
            new DataTypeTaskIds(),
            new SchemaRefs()
        );

        Assert.Contains($"{AppDist}/application/application-metadata.schema.v1.json", run.Text(AppPaths.Metadata));
        Assert.Contains("\"taskIds\"", run.Text(AppPaths.Metadata));
    }
}
