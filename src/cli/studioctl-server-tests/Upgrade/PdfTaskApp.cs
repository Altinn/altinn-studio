using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class PdfTaskApp
{
    private const string Namespaces =
        "xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" "
        + "xmlns:altinn=\"http://altinn.no/process\" "
        + "xmlns:bpmndi=\"http://www.omg.org/spec/BPMN/20100524/DI\" "
        + "xmlns:dc=\"http://www.omg.org/spec/DD/20100524/DC\" "
        + "xmlns:di=\"http://www.omg.org/spec/DD/20100524/DI\"";

    internal static string Metadata(params string[] dataTypes) =>
        $$"""
            {
              "id": "ttd/myapp",
              "dataTypes": [
            {{string.Join(",\n", dataTypes)}}
              ]
            }
            """;

    internal static string FormDataType(
        string id,
        string taskId,
        bool enablePdfCreation = true,
        bool autoCreate = true
    ) =>
        $$"""
            {
              "id": "{{id}}",
              "taskId": "{{taskId}}",
              "enablePdfCreation": {{(enablePdfCreation ? "true" : "false")}},
              "appLogic": {
                "autoCreate": {{(autoCreate ? "true" : "false")}},
                "classRef": "Altinn.App.Models.{{id}}"
              }
            }
            """;

    internal static string AttachmentDataType(string id, bool enablePdfCreation) =>
        $$"""
            {
              "id": "{{id}}",
              "enablePdfCreation": {{(enablePdfCreation ? "true" : "false")}}
            }
            """;

    internal static string Process(params string[] elements) =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"
        + $"<bpmn:definitions {Namespaces} id=\"Definitions_1\" targetNamespace=\"http://bpmn.io/schema/bpmn\">\n"
        + "  <bpmn:process id=\"Process_1\">\n"
        + string.Join("\n", elements)
        + "\n  </bpmn:process>\n</bpmn:definitions>";

    internal static string StartEvent(string id) => $"    <bpmn:startEvent id=\"{id}\" />";

    internal static string EndEvent(string id) => $"    <bpmn:endEvent id=\"{id}\" />";

    internal static string Gateway(string id) => $"    <bpmn:exclusiveGateway id=\"{id}\" />";

    internal static string Task(string id, string taskType, string[]? actions = null)
    {
        var actionsXml = actions is null
            ? ""
            : "\n          <altinn:actions>"
                + string.Join("", actions.Select(a => $"<altinn:action>{a}</altinn:action>"))
                + "</altinn:actions>";
        return $"""
                <bpmn:task id="{id}" name="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{taskType}</altinn:taskType>{actionsXml}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
            """;
    }

    internal static string PdfServiceTask(string id, string? autoPdfTaskId = null)
    {
        var config = autoPdfTaskId is null
            ? ""
            : $"\n          <altinn:pdfConfig><altinn:autoPdfTaskIds><altinn:taskId>{autoPdfTaskId}</altinn:taskId></altinn:autoPdfTaskIds></altinn:pdfConfig>";
        return $"""
                <bpmn:serviceTask id="{id}" name="Lag PDF">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>pdf</altinn:taskType>{config}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
            """;
    }

    internal static string Flow(string id, string source, string target) =>
        $"    <bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\" />";

    internal static string ConditionalFlow(string id, string source, string target, string condition) =>
        $"""
                <bpmn:sequenceFlow id="{id}" sourceRef="{source}" targetRef="{target}">
                  <bpmn:conditionExpression>{condition}</bpmn:conditionExpression>
                </bpmn:sequenceFlow>
            """;

    internal static XElement ProcessOf(UpgradeRun run)
    {
        var doc = XDocument.Parse(run.Text(AppPaths.Process));
        var root = doc.Root ?? throw new InvalidOperationException("process.bpmn has no root element");
        return root.Elements().Single(e => e.Name.LocalName == "process");
    }

    internal static XElement? ElementById(XElement process, string id) =>
        process.Elements().FirstOrDefault(e => e.Attribute("id")?.Value == id);
}
