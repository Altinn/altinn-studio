using System.Text.Json.Nodes;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class SubformPdfConfigMigrationTests : IDisposable
{
    private const string ProcessPath = "config/process/process.bpmn";

    /// <summary>The copy Altinn Studio generates in a subform PDF task's folder.</summary>
    private const string GeneratedCopy =
        """{ "id": "Subform", "type": "Subform", "layoutSet": "SubformFolder", "hidden": true }""";

    /// <summary>A waiting page in a subform PDF task's folder, next to the copy.</summary>
    private const string WaitingPage = """
        { "size": "L", "id": "service-task-waiting-title", "type": "Heading", "textResourceBindings": { "title": "service_task.waiting_title" } },
        { "id": "service-task-waiting-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task.waiting_body" } }
        """;

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Migrate() =>
        TempAppFolder.ApplyAsync(SubformPdfConfigMigration.Plan(_app.Root, TestContext.Current.CancellationToken));

    [Fact]
    public async Task NamesTheSubformFolderAndRemovesTheCopy()
    {
        _app.Write(
            ProcessPath,
            Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", "Subform", "SubformModel"))
        );
        WriteSubformFolder("SubformFolder", "SubformModel");
        // A folder named after the component, which the copy does not point at.
        WriteSubformFolder("Subform", "SubformModel");
        WriteTaskFolder("SubformPdf", WaitingPage + ",\n" + GeneratedCopy);

        var result = await Migrate();

        Assert.Equal(["pdf.updatedSubformTask", "pdf.subformMetadataKey"], result.Findings.Select(f => f.Code));
        Assert.Contains("UI folder 'SubformFolder'", result.Findings[0].Message, StringComparison.Ordinal);
        Assert.Contains("Subform component 'Subform'", result.Findings[0].Message, StringComparison.Ordinal);
        Assert.Equal("SubformPdf", Assert.Single(result.Findings[1].Evidence).Symbol);
        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")),
            _app.Read(ProcessPath)
        );
        Assert.Equal(["service-task-waiting-title", "service-task-waiting-body"], ComponentIds("SubformPdf"));
        Assert.True(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "SubformFolder")));
        Assert.Contains(
            result.Warnings,
            w => w.Contains("Removed the Subform component from ui/SubformPdf", StringComparison.Ordinal)
        );
        Assert.Contains(result.Warnings, w => w.Contains("metadata key subformUiFolder", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RemovesAFullCopyFromTheV8WaitingPage()
    {
        // The v8 waiting page Altinn Studio generated for a PDF task, and a copy with the component's settings.
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder(
            "SubformPdf",
            """
            { "size": "L", "id": "service-task-title", "type": "Heading", "textResourceBindings": { "title": "service_task_custom_pdf_default.title" } },
            { "id": "service-task-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.body" } },
            { "id": "service-task-help-text", "type": "Paragraph", "textResourceBindings": { "title": "service_task_custom_pdf_default.help_text" } },
            { "id": "service-task-button-group", "type": "ButtonGroup", "children": ["service-task-retry-button", "service-task-back-button"] },
            { "id": "service-task-retry-button", "type": "Button", "textResourceBindings": { "title": "service_task_custom_pdf_default.retry_button" } },
            { "id": "service-task-back-button", "type": "ActionButton", "textResourceBindings": { "title": "service_task_custom_pdf_default.back_button" }, "action": "reject", "buttonStyle": "secondary" },
            { "id": "Subform", "type": "Subform", "layoutSet": "SubformFolder", "textResourceBindings": { "title": "Side1.Subform.title" }, "tableColumns": [], "hidden": true }
            """
        );

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            [
                "service-task-title",
                "service-task-body",
                "service-task-help-text",
                "service-task-button-group",
                "service-task-retry-button",
                "service-task-back-button",
            ],
            ComponentIds("SubformPdf")
        );
    }

    [Fact]
    public async Task RemovesOnlyTheCopyFromAPageWithOtherContent()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy + ",\n" + """{ "id": "custom-text", "type": "Paragraph" }""");
        _app.Write("ui/SubformPdf/RuleHandler.js", "// custom");

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), _app.Read(ProcessPath));
        Assert.Equal(["custom-text"], ComponentIds("SubformPdf"));
        Assert.True(File.Exists(Path.Combine(_app.Root, "App", "ui", "SubformPdf", "RuleHandler.js")));
    }

    [Fact]
    public async Task DoesNotRewriteTheProcessFromACopyOnAnAmbiguousPage()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy + """, {"other":{"id":1,"id":2}}""");

        var plan = await SubformPdfConfigMigration.Plan(_app.Root, TestContext.Current.CancellationToken);

        Assert.True(plan.RequiresManualFollowUp);
        var finding = Assert.Single(plan.Findings);
        Assert.Equal("pdf.unreadableSubformPages", finding.Code);
        Assert.Equal("App/ui/SubformPdf/layouts/ServiceTask.json", finding.Evidence[1].Path);
        Assert.Contains("SubformPdf", Assert.Single(plan.Todos), StringComparison.Ordinal);
        Assert.Empty(plan.Edits);
        Assert.Equal(process, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyIsMissing()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", WaitingPage);

        var result = await Migrate();

        Assert.True(result.RequiresManualFollowUp);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.True(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "SubformPdf")));
        var todo = Assert.Single(result.Todos);
        Assert.Contains("'SubformPdf'", todo, StringComparison.Ordinal);
        Assert.Contains("no Subform component with id 'Subform'", todo, StringComparison.Ordinal);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("metadata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyIsAmbiguous()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteSubformFolder("OtherFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy);
        _app.Write(
            "ui/SubformPdf/layouts/Other.json",
            """{ "data": { "layout": [{ "id": "Subform", "type": "Subform", "layoutSet": "OtherFolder" }] } }"""
        );

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Contains("has 2 Subform component", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task LeavesTheTaskUnchangedWhenTheCopyNamesAFolderOutsideUi()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        WriteTaskFolder("SubformPdf", """{ "id": "Subform", "type": "Subform", "layoutSet": ".." }""");

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Contains("which is not a UI folder", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MigratesTwoSubformPdfTasks()
    {
        _app.Write(
            ProcessPath,
            Process(
                SubformPdfTask("SubformPdf_A", "Subform", "SubformModel", filenameTextResourceKey: "pdf.name"),
                SubformPdfTask("SubformPdf_B", "Vehicles", "VehicleModel")
            )
        );
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteSubformFolder("VehicleFolder", "VehicleModel");
        WriteTaskFolder("SubformPdf_A", GeneratedCopy);
        WriteTaskFolder(
            "SubformPdf_B",
            """{ "id": "Vehicles", "type": "Subform", "layoutSet": "VehicleFolder", "hidden": true }"""
        );

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            Process(
                SubformPdfTask("SubformPdf_A", uiFolder: "SubformFolder", filenameTextResourceKey: "pdf.name"),
                SubformPdfTask("SubformPdf_B", uiFolder: "VehicleFolder")
            ),
            _app.Read(ProcessPath)
        );
        Assert.Empty(ComponentIds("SubformPdf_A"));
        Assert.Empty(ComponentIds("SubformPdf_B"));
        Assert.Contains(
            "[SubformPdf_A, SubformPdf_B]",
            Assert.Single(result.Warnings, w => w.Contains("metadata", StringComparison.Ordinal)),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task DoesNothingWithoutASubformPdfTask()
    {
        var process = Process(Task("Task_1", "data"), ServiceTask("Task_Pdf", "pdf"));
        _app.Write(ProcessPath, process);
        WriteTaskFolder("Task_Pdf", WaitingPage);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.True(Directory.Exists(Path.Combine(_app.Root, "App", "ui", "Task_Pdf")));
    }

    [Fact]
    public async Task DoesNothingOnASecondRun()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy);
        await Migrate();
        var migrated = _app.Read(ProcessPath);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(migrated, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task WaitsForTheLayoutSetConversion()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        _app.Write("ui/layout-sets.json", """{ "sets": [] }""");

        var result = await Migrate();

        Assert.Contains("layout-sets.json", Assert.Single(result.Todos), StringComparison.Ordinal);
        Assert.Equal(process, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task ReportsASubformFolderWithAnotherDataType()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "OtherModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), _app.Read(ProcessPath));
        Assert.Contains("defaultDataType 'OtherModel'", Assert.Single(result.Todos), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GivesASubformFolderWithoutADataTypeTheTasksDataType()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        _app.Write("ui/SubformFolder/Settings.json", """{ "type": "subform", "pages": { "order": ["Page"] } }""");
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), _app.Read(ProcessPath));
        Assert.Equal(
            "SubformModel",
            JsonNode.Parse(_app.Read("ui/SubformFolder/Settings.json"))?["defaultDataType"]?.GetValue<string>()
        );
        Assert.Contains(
            result.Warnings,
            w =>
                w.Contains(
                    "\"defaultDataType\": \"SubformModel\" to ui/SubformFolder/Settings.json",
                    StringComparison.Ordinal
                )
        );
    }

    [Fact]
    public async Task ReportsASubformFolderWithoutADataTypeWhenTheTaskHasNone()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform")));
        var settings = """{ "type": "subform", "pages": { "order": ["Page"] } }""";
        _app.Write("ui/SubformFolder/Settings.json", settings);
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), _app.Read(ProcessPath));
        Assert.Equal(settings, _app.Read("ui/SubformFolder/Settings.json"));
        Assert.Contains(
            "had no subformDataTypeId, and ui/SubformFolder/Settings.json has no defaultDataType",
            Assert.Single(result.Todos),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public async Task ReportsTwoTasksThatGiveOneSubformFolderDifferentDataTypes()
    {
        _app.Write(
            ProcessPath,
            Process(
                SubformPdfTask("SubformPdf_A", "Subform", "ModelA"),
                SubformPdfTask("SubformPdf_B", "Subform", "ModelB")
            )
        );
        _app.Write("ui/SubformFolder/Settings.json", """{ "type": "subform", "pages": { "order": ["Page"] } }""");
        WriteTaskFolder("SubformPdf_A", GeneratedCopy);
        WriteTaskFolder("SubformPdf_B", GeneratedCopy);

        var plan = await SubformPdfConfigMigration.Plan(_app.Root, TestContext.Current.CancellationToken);
        var settings = Assert.IsType<WorkspaceEdit.WriteFile>(
            Assert.Single(plan.Edits, edit => Path.GetFileName(edit.Path) == "Settings.json")
        );
        Assert.Equal(_app.ReadBytes("ui/SubformFolder/Settings.json"), settings.Expected);
        var result = TempAppFolder.Apply(plan);

        Assert.Equal(
            "ModelA",
            JsonNode.Parse(_app.Read("ui/SubformFolder/Settings.json"))?["defaultDataType"]?.GetValue<string>()
        );
        var todo = Assert.Single(result.Todos);
        Assert.Contains("'SubformPdf_B' had subformDataTypeId 'ModelB'", todo, StringComparison.Ordinal);
        Assert.Contains("defaultDataType 'ModelA'", todo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MarksTheSubformFolderAsASubform()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "SubformModel");
        const string settings = """
            {
              "pages": {
                "order": [
                  "Page"
                ]
              },
              "defaultDataType": "SubformModel"
            }

            """;
        _app.WriteBytes(
            "ui/SubformFolder/Settings.json",
            [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(settings.Replace("\n", "\r\n"))]
        );
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        var expected = settings.Replace("\n}", ",\n  \"type\": \"subform\"\n}", StringComparison.Ordinal);
        Assert.Equal(
            [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(expected.Replace("\n", "\r\n"))],
            _app.ReadBytes("ui/SubformFolder/Settings.json")
        );
        Assert.Contains(
            result.Warnings,
            w => w.Contains("\"type\": \"subform\" to ui/SubformFolder/Settings.json", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task PreservesMixedCaseSettingsWithoutInsertingASecondBinding()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        const string settings = """{ "Type": "subform", "DefaultDataType": "SubformModel" }""";
        _app.Write("ui/SubformFolder/Settings.json", settings);
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")), _app.Read(ProcessPath));
        Assert.Equal(settings, _app.Read("ui/SubformFolder/Settings.json"));
    }

    [Theory]
    [InlineData("""{ "DefaultDataType": "first", "defaultDataType": "second" }""")]
    [InlineData("""{ "type": "subform", "Type": "receipt" }""")]
    public async Task AmbiguousSettingsKeepTheOriginalProcessAndComponent(string settings)
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel"));
        _app.Write(ProcessPath, process);
        _app.Write("ui/SubformFolder/Settings.json", settings);
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.Contains("ambiguous", Assert.Single(result.Todos), StringComparison.Ordinal);
        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(["Subform"], ComponentIds("SubformPdf"));
        Assert.Equal(settings, _app.Read("ui/SubformFolder/Settings.json"));
    }

    [Fact]
    public async Task LeavesTheTypeOfAMarkedSubformFolder()
    {
        _app.Write(ProcessPath, Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")));
        WriteSubformFolder("SubformFolder", "SubformModel");
        var settings = _app.Read("ui/SubformFolder/Settings.json");
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        await Migrate();

        Assert.Equal(settings, _app.Read("ui/SubformFolder/Settings.json"));
    }

    [Fact]
    public async Task KeepsCrlfAndByteOrderMark()
    {
        var process = Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")).Replace("\n", "\r\n") + "\r\n";
        _app.WriteBytes(ProcessPath, [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(process)]);
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        await Migrate();

        var expected = Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")).Replace("\n", "\r\n") + "\r\n";
        Assert.Equal([0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(expected)], _app.ReadBytes(ProcessPath));
    }

    [Fact]
    public async Task KeepsCarriageReturnLineEndings()
    {
        _app.Write(
            ProcessPath,
            Process(SubformPdfTask("SubformPdf", "Subform", "SubformModel")).Replace("\n", "\r") + "\r"
        );
        WriteSubformFolder("SubformFolder", "SubformModel");
        WriteTaskFolder("SubformPdf", GeneratedCopy);

        var result = await Migrate();

        Assert.False(result.RequiresManualFollowUp);
        Assert.Equal(
            Process(SubformPdfTask("SubformPdf", uiFolder: "SubformFolder")).Replace("\n", "\r") + "\r",
            _app.Read(ProcessPath)
        );
    }

    /// <summary>
    /// A subform PDF task: the v8 configuration when <paramref name="componentId"/> is set, the v9 one when
    /// <paramref name="uiFolder"/> is.
    /// </summary>
    private static string SubformPdfTask(
        string id,
        string? componentId = null,
        string? dataTypeId = null,
        string? uiFolder = null,
        string? filenameTextResourceKey = null
    )
    {
        var settings = new List<string>();
        if (filenameTextResourceKey is not null)
            settings.Add($"<altinn:filenameTextResourceKey>{filenameTextResourceKey}</altinn:filenameTextResourceKey>");
        if (componentId is not null)
            settings.Add($"<altinn:subformComponentId>{componentId}</altinn:subformComponentId>");
        if (dataTypeId is not null)
            settings.Add($"<altinn:subformDataTypeId>{dataTypeId}</altinn:subformDataTypeId>");
        if (uiFolder is not null)
            settings.Add($"<altinn:subformUiFolder>{uiFolder}</altinn:subformUiFolder>");

        return $"""
                <bpmn:serviceTask id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>subformPdf</altinn:taskType>
                      <altinn:subformPdfConfig>
            {string.Join("\n", settings.Select(s => "            " + s))}
                      </altinn:subformPdfConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
            """;
    }

    private void WriteSubformFolder(string folder, string dataType)
    {
        _app.Write($"ui/{folder}/Settings.json", $$"""{ "type": "subform", "defaultDataType": "{{dataType}}" }""");
        _app.Write($"ui/{folder}/layouts/Page.json", """{ "data": { "layout": [] } }""");
    }

    /// <summary>The ids of the components on the ServiceTask page of a subform PDF task's own UI folder.</summary>
    private List<string?> ComponentIds(string taskId) =>
        [
            .. (
                JsonNode.Parse(_app.Read($"ui/{taskId}/layouts/ServiceTask.json"))?["data"]?["layout"] as JsonArray
                ?? []
            ).Select(component => component?["id"]?.GetValue<string>()),
        ];

    /// <summary>A subform PDF task's own UI folder, with one page holding <paramref name="components"/>.</summary>
    private void WriteTaskFolder(string taskId, string components)
    {
        _app.Write(
            $"ui/{taskId}/Settings.json",
            """{ "pages": { "order": ["ServiceTask"] }, "defaultDataType": "Model" }"""
        );
        _app.Write($"ui/{taskId}/layouts/ServiceTask.json", $$"""{ "data": { "layout": [{{components}}] } }""");
    }
}
