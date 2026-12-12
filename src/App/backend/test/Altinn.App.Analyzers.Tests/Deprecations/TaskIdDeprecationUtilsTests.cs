using Altinn.App.Analyzers.Deprecations;
using Altinn.App.Analyzers.Tests.Fixtures;
using Altinn.Studio.Common.AppTesting;
using Microsoft.CodeAnalysis;

namespace Altinn.App.Analyzers.Tests.Deprecations;

public class TaskIdDeprecationUtilsTests
{
    private const string Path = "/repo/" + TestApp.MetadataPath;

    private static List<Diagnostic> Collect(string json)
    {
        var diagnostics = new List<Diagnostic>();
        TaskIdDeprecationUtils.CollectDiagnostics(
            new InMemoryAdditionalText(Path, json),
            CancellationToken.None,
            diagnostics
        );
        return diagnostics;
    }

    private static string Metadata(params string[] dataTypes) =>
        $$"""
            {
              "id": "ttd/app",
              "dataTypes": [
                {{string.Join(",\n    ", dataTypes)}}
              ]
            }
            """;

    public static TheoryData<string, string?, string?> UpgradeInputs =>
        new()
        {
            { TaskBindingApps.Legacy.ReadText(TestApp.MetadataPath), "ALTINNAPP0603", "\"Task_1\"" },
            { TaskBindingApps.Commented.ReadText(TestApp.MetadataPath), "ALTINNAPP0603", "\"Task_1\"" },
            { TaskBindingApps.Duplicate.ReadText(TestApp.MetadataPath), "ALTINNAPP0603", "\"Task_2\"" },
            { TaskBindingApps.Conflicting.ReadText(TestApp.MetadataPath), "ALTINNAPP0604", "\"Task_1\"" },
            { TaskBindingApps.EmptyTaskId.ReadText(TestApp.MetadataPath), null, null },
        };

    [Theory]
    [MemberData(nameof(UpgradeInputs))]
    public void Reports_The_Effective_Binding_On_The_Upgrade_Inputs(string json, string? code, string? value)
    {
        var diagnostics = Collect(json);
        if (code is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(code, diagnostic.Id);
        var span = diagnostic.Location.SourceSpan;
        Assert.Equal(value, json.Substring(span.Start, span.Length));
    }

    [Fact]
    public void A_Task_Id_Without_Task_Ids_Is_An_Error_On_The_Task_Id()
    {
        var json = Metadata("""{ "id": "model", "taskId": "Task_1" }""");

        var diagnostic = Assert.Single(Collect(json));

        Assert.Equal(Diagnostics.Deprecations.TaskId.Id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "'taskId' on dataType 'model' is no longer supported by this version of the app backend, so the data type "
                + "is bound to no task: it is not auto-created or validated in 'Task_1', and users can change its data "
                + "in every task. Replace it with \"taskIds\": [\"Task_1\"]; studioctl app upgrade v9 does this.",
            diagnostic.GetMessage()
        );
        Assert.Equal(Path, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(
            "\"Task_1\"",
            json.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)
        );
    }

    [Theory]
    [InlineData("""{ "id": "model", "taskId": "Task_1", "taskIds": null }""")]
    [InlineData("""{ "id": "model", "taskId": "Task_1", "taskIds": "Task_1" }""")]
    [InlineData("""{ "ID": "model", "TaskId": "Task_1" }""")]
    public void Every_Task_Id_Without_A_Task_Ids_List_Is_An_Error(string dataType)
    {
        Assert.Equal(Diagnostics.Deprecations.TaskId.Id, Assert.Single(Collect(Metadata(dataType))).Id);
    }

    [Fact]
    public void A_Task_Id_Beside_Task_Ids_Is_A_Warning_On_The_Task_Id()
    {
        var json = Metadata("""{ "id": "model", "taskId": "Task_1", "taskIds": ["Task_2", "Task_3"] }""");

        var diagnostic = Assert.Single(Collect(json));

        Assert.Equal(Diagnostics.Deprecations.TaskIdNextToTaskIds.Id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(
            "'taskId' on dataType 'model' is no longer supported by this version of the app backend and is ignored, so "
                + "the data type is bound only to the tasks in its taskIds. Remove the taskId 'Task_1', and list every "
                + "task the data belongs to in taskIds.",
            diagnostic.GetMessage()
        );
        Assert.Equal(
            "\"Task_1\"",
            json.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)
        );
    }

    [Theory]
    [InlineData("""{ "id": "model", "taskId": "Task_1", "taskIds": [] }""")]
    [InlineData("""{ "id": "model", "taskId": "Task_1", "taskIds": ["Task_1"] }""")]
    [InlineData("""{ "ID": "model", "TaskId": "Task_1", "TASKIDS": ["Task_2"] }""")]
    public void Every_Task_Id_Beside_A_Task_Ids_List_Is_A_Warning(string dataType)
    {
        Assert.Equal(Diagnostics.Deprecations.TaskIdNextToTaskIds.Id, Assert.Single(Collect(Metadata(dataType))).Id);
    }

    [Theory]
    [InlineData("""{ "id": "model", "taskIds": ["Task_1"] }""")]
    [InlineData("""{ "id": "model", "taskIds": [] }""")]
    [InlineData("""{ "id": "model", "taskIds": null }""")]
    [InlineData("""{ "id": "model" }""")]
    // An empty taskId binds no task in v8 either.
    [InlineData("""{ "id": "model", "taskId": "" }""")]
    [InlineData("""{ "id": "model", "taskId": "", "taskIds": ["Task_1"] }""")]
    [InlineData("""{ "id": "model", "taskId": null, "taskIds": ["Task_1"] }""")]
    public void A_Data_Type_Without_A_Task_Id_Is_Valid(string dataType)
    {
        Assert.Empty(Collect(Metadata(dataType)));
    }

    [Fact]
    public void Every_Data_Type_Is_Checked()
    {
        var json = Metadata(
            """{ "id": "a", "taskId": "Task_A", "taskIds": ["Task_2"] }""",
            """{ "id": "b", "taskId": "Task_B" }""",
            """{ "id": "c", "taskIds": ["Task_3"] }"""
        );

        Assert.Equal(
            [
                ("\"Task_A\"", Diagnostics.Deprecations.TaskIdNextToTaskIds.Id),
                ("\"Task_B\"", Diagnostics.Deprecations.TaskId.Id),
            ],
            Collect(json).Select(d => (json.Substring(d.Location.SourceSpan.Start, d.Location.SourceSpan.Length), d.Id))
        );
    }

    [Theory]
    [InlineData("{ \"dataTypes\": [ { \"id\": \"model\", \"taskId\": \"Task_1\" ")]
    [InlineData("[]")]
    [InlineData("{ }")]
    public void Unreadable_Applicationmetadata_Is_Ignored(string json)
    {
        Assert.Empty(Collect(json));
    }
}
