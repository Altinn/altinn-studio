using Altinn.App.Core.Internal.App;

namespace Altinn.App.Core.Tests.Internal.App;

public sealed class AppFilesServiceTests : IDisposable
{
    private readonly DirectoryInfo _appDir = Directory.CreateTempSubdirectory("AppFilesServiceTests-");

    public void Dispose() => _appDir.Delete(recursive: true);

    [Fact]
    public void Every_property_reads_the_current_snapshot()
    {
        WriteApp(title: "First", policy: "<policy>1</policy>", process: "<process>1</process>", folder: "Task_1");
        var accessor = TestAppFiles.Load(_appDir.FullName);
        IAppFiles appFiles = new AppFilesService(accessor);

        Assert.Same(accessor.Parsed.ApplicationMetadata, appFiles.ApplicationMetadata);
        Assert.Equal("First", appFiles.ApplicationMetadata.Title["es"]);
        Assert.Equal("<policy>1</policy>", appFiles.PolicyAsString);
        Assert.Equal("<process>1</process>", appFiles.ProcessDefinitionAsString);
        Assert.Equal(accessor.Parsed.UiFolders, appFiles.UiFolders);
        Assert.Equal("Task_1", Assert.Single(appFiles.UiFolders).Name);

        // As in Development, when the files change on disk
        WriteApp(title: "Second", policy: "<policy>2</policy>", process: "<process>2</process>", folder: "Task_2");
        accessor.Update(AppFilesLoader.Load(_appDir.FullName));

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
        WriteApp(title: "Title");
        var accessor = TestAppFiles.Load(_appDir.FullName);
        IAppFiles appFiles = new AppFilesService(accessor);

        accessor.SetRuntimeValues(new AppRuntimeValues(new Dictionary<string, bool> { ["feature"] = true }, ["api"]));

        Assert.True(appFiles.ApplicationMetadata.Features["feature"]);
        Assert.Equal<string>(["api"], appFiles.ApplicationMetadata.ExternalApiIds);
        Assert.Equal("new-instance", appFiles.ApplicationMetadata.OnEntry?.Show);
    }

    [Fact]
    public void The_policy_and_the_process_throw_when_the_app_has_none()
    {
        WriteApp(title: "Title");
        IAppFiles appFiles = new AppFilesService(TestAppFiles.Load(_appDir.FullName));

        Assert.Throws<FileNotFoundException>(() => appFiles.PolicyAsString);
        Assert.Throws<ApplicationConfigException>(() => appFiles.ProcessDefinitionAsString);
        Assert.Empty(appFiles.UiFolders);
    }

    private void WriteApp(string title, string? policy = null, string? process = null, string? folder = null)
    {
        WriteFile(
            "config/applicationmetadata.json",
            $$"""
            {
                "id": "ttd/app",
                "title": { "es": "{{title}}" },
                "dataTypes": [{ "id": "main", "appLogic": { "classRef": "Model.Main" } }]
            }
            """
        );
        if (policy is not null)
        {
            WriteFile("config/authorization/policy.xml", policy);
        }
        if (process is not null)
        {
            WriteFile("config/process/process.bpmn", process);
        }
        if (folder is not null)
        {
            WriteFile(
                $"ui/{folder}/Settings.json",
                """{ "defaultDataType": "main", "pages": { "order": ["page1"] } }"""
            );
            WriteFile($"ui/{folder}/layouts/page1.json", """{ "data": { "layout": [] } }""");
        }
    }

    private void WriteFile(string relativePath, string contents)
    {
        string path = Path.Join(_appDir.FullName, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }
}
