using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class TaskPages
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\"";

    /// <summary>A waiting page in a subform PDF task's folder, next to the copy.</summary>
    public const string WaitingPage = """
        { "size": "L", "id": "service-task-waiting-title", "type": "Heading", "textResourceBindings": { "title": "service_task.waiting_title" } },
        { "id": "service-task-waiting-body", "type": "Paragraph", "textResourceBindings": { "title": "service_task.waiting_body" } }
        """;

    public static string Process(params string[] tasks) =>
        $"<bpmn:definitions {Namespaces}>\n  <bpmn:process id=\"p\">\n"
        + string.Join("\n", tasks)
        + "\n  </bpmn:process>\n</bpmn:definitions>\n";

    public static string Task(string id, string type, string element = "task") =>
        $"""
                <bpmn:{element} id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{type}</altinn:taskType>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:{element}>
            """;

    public static string SubformPdfTask(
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

    public static TestApp SubformApp(string taskPageComponents) =>
        TestApp
            .Empty()
            .WithFile(
                AppPaths.Process,
                Process(Task("Task_1", "data"), SubformPdfTask("SubformPdf", "Subform", "SubformModel"))
            )
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"Model"},{"id":"SubformModel"}]}""")
            .WithFile(
                AppPaths.LayoutSets,
                """
                {
                  "sets": [
                    { "id": "form", "dataType": "Model", "tasks": ["Task_1"] },
                    { "id": "subform", "dataType": "SubformModel", "type": "subform" },
                    { "id": "subform-pdf", "dataType": "Model", "tasks": ["SubformPdf"] }
                  ]
                }
                """
            )
            .WithFile("App/ui/form/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile(
                "App/ui/form/layouts/Page1.json",
                """{ "data": { "layout": [{ "id": "Subform", "type": "Subform", "layoutSet": "subform" }] } }"""
            )
            .WithFile("App/ui/subform/Settings.json", """{ "pages": { "order": ["Page1"] } }""")
            .WithFile("App/ui/subform/layouts/Page1.json", """{ "data": { "layout": [] } }""")
            .WithFile("App/ui/subform-pdf/Settings.json", """{ "pages": { "order": ["ServiceTask"] } }""")
            .WithFile(
                "App/ui/subform-pdf/layouts/ServiceTask.json",
                $$"""{ "data": { "layout": [{{taskPageComponents}}] } }"""
            );
}
