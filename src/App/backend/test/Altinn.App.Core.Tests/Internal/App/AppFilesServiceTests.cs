using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class AppFilesServiceTests
{
    [Fact]
    public void Every_property_reads_the_current_snapshot()
    {
        var accessor = App(
                title: "First",
                policy: "<policy>1</policy>",
                process: "<process>1</process>",
                folder: "Task_1"
            )
            .Accessor();
        IAppFiles appFiles = new AppFilesService(accessor);

        Assert.Same(accessor.Parsed.ApplicationMetadata, appFiles.ApplicationMetadata);
        Assert.Equal("First", appFiles.ApplicationMetadata.Title["es"]);
        Assert.Equal("<policy>1</policy>", appFiles.PolicyAsString);
        Assert.Equal("<process>1</process>", appFiles.ProcessDefinitionAsString);
        Assert.Equal(accessor.Parsed.UiFolders, appFiles.UiFolders);
        Assert.Equal("Task_1", Assert.Single(appFiles.UiFolders).Name);

        // As in Development, when the files change on disk
        accessor.Update(
            App(title: "Second", policy: "<policy>2</policy>", process: "<process>2</process>", folder: "Task_2")
                .With("ui/Task_1/Settings.json", """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }""")
                .With("ui/Task_1/layouts/page1.json", """{ "data": { "layout": [] } }""")
                .Load()
        );

        Assert.Same(accessor.Parsed.ApplicationMetadata, appFiles.ApplicationMetadata);
        Assert.Equal("Second", appFiles.ApplicationMetadata.Title["es"]);
        Assert.Equal("<policy>2</policy>", appFiles.PolicyAsString);
        Assert.Equal("<process>2</process>", appFiles.ProcessDefinitionAsString);
        Assert.Equal(accessor.Parsed.UiFolders, appFiles.UiFolders);
        Assert.Equal(["Task_1", "Task_2"], appFiles.UiFolders.Select(folder => folder.Name));
    }

    [Fact]
    public void The_application_metadata_has_the_runtime_values()
    {
        var accessor = App(title: "Title").Accessor();
        IAppFiles appFiles = new AppFilesService(accessor);

        accessor.SetRuntimeValues(new AppRuntimeValues(new Dictionary<string, bool> { ["feature"] = true }, ["api"]));

        Assert.True(appFiles.ApplicationMetadata.Features["feature"]);
        Assert.Equal<string>(["api"], appFiles.ApplicationMetadata.ExternalApiIds);
        Assert.Equal("new-instance", appFiles.ApplicationMetadata.OnEntry?.Show);
    }

    [Fact]
    public void The_policy_and_the_process_throw_when_the_app_has_none()
    {
        IAppFiles appFiles = new AppFilesService(App(title: "Title").Accessor());

        Assert.Throws<FileNotFoundException>(() => appFiles.PolicyAsString);
        Assert.Throws<ApplicationConfigException>(() => appFiles.ProcessDefinitionAsString);
        Assert.Empty(appFiles.UiFolders);
    }

    private static TestApp App(string title, string? policy = null, string? process = null, string? folder = null)
    {
        var app = TestApp.Files(
            (
                "config/applicationmetadata.json",
                $$"""
                {
                    "id": "ttd/app",
                    "org": "ttd",
                    "title": { "es": "{{title}}" },
                    "dataTypes": [{ "id": "main", "appLogic": { "classRef": "Model.Main" } }]
                }
                """
            )
        );
        if (policy is not null)
        {
            app = app.With("config/authorization/policy.xml", policy);
        }
        if (process is not null)
        {
            app = app.With("config/process/process.bpmn", process);
        }
        if (folder is not null)
        {
            app = app.With(
                    $"ui/{folder}/Settings.json",
                    """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""
                )
                .With($"ui/{folder}/layouts/page1.json", """{ "data": { "layout": [] } }""");
        }

        return app;
    }
}
