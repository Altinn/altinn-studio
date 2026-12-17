using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class Bpmn
{
    public static string Process(params string[] elements) =>
        "<bpmn:definitions xmlns:bpmn=\"http://www.omg.org/spec/BPMN/20100524/MODEL\" xmlns:altinn=\"http://altinn.no/process\">\n  <bpmn:process id=\"p\">\n"
        + string.Concat(elements.Select(element => "    " + element + "\n"))
        + "  </bpmn:process>\n</bpmn:definitions>\n";

    public static string Task(string id, string type, string element = "task") =>
        $"<bpmn:{element} id=\"{id}\"><bpmn:extensionElements><altinn:taskExtension><altinn:taskType>{type}</altinn:taskType></altinn:taskExtension></bpmn:extensionElements></bpmn:{element}>";

    public static string ServiceTask(string id, string type) => Task(id, type, "serviceTask");

    public static string StartEvent(string id) => $"<bpmn:startEvent id=\"{id}\" />";

    public static string EndEvent(string id) => $"<bpmn:endEvent id=\"{id}\" />";

    public static string Gateway(string id) => $"<bpmn:exclusiveGateway id=\"{id}\" />";

    public static string Flow(string source, string target) =>
        $"<bpmn:sequenceFlow id=\"{source}-{target}\" sourceRef=\"{source}\" targetRef=\"{target}\" />";

    public static string Flow(string id, string source, string target) =>
        $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\" />";

    public static string Flow(string id, string source, string target, string condition) =>
        $"<bpmn:sequenceFlow id=\"{id}\" sourceRef=\"{source}\" targetRef=\"{target}\"><bpmn:conditionExpression>{condition}</bpmn:conditionExpression></bpmn:sequenceFlow>";

    public static async Task<UpgradeStep> Run(string process, IMigration migration)
    {
        var run = await UpgradeRun.Of(TestApp.Empty().WithFile(AppPaths.Process, process), migration);
        Assert.Equal(process, run.Text(AppPaths.Process));
        return run.Step(migration.Id);
    }
}
