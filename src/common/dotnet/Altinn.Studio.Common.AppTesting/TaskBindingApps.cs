using System.Xml.Linq;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.AppTesting;

/// <summary>
/// The same input documents for compiler diagnostics and upgrades. Each consumer specifies its own expected
/// outcome because the effective value alone does not determine which declarations can safely be rewritten.
/// </summary>
public static class TaskBindingApps
{
    /// <summary>A single v8 binding.</summary>
    public static TestApp Legacy { get; } =
        TestApp.MinimalV8().WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1"}]}""");

    /// <summary>The same binding in a document with a comment.</summary>
    public static TestApp Commented { get; } =
        Legacy.WithFile(AppPaths.Metadata, """{/* c */"dataTypes":[{"id":"model","taskId":"Task_1"}]}""");

    /// <summary>Two declarations of the same property with different values.</summary>
    public static TestApp Duplicate { get; } =
        Legacy.WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1","taskId":"Task_2"}]}""");

    /// <summary>The v9 list names a different task from the v8 binding.</summary>
    public static TestApp Conflicting { get; } =
        Legacy.WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":"Task_1","taskIds":["Task_2"]}]}""");

    /// <summary>A redundant declaration that binds no task.</summary>
    public static TestApp EmptyTaskId { get; } =
        Legacy.WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","taskId":""}]}""");

    /// <summary>A v8 layout referring to the second of two models whose IDs differ only by case.</summary>
    public static TestApp FormLayout { get; } =
        SingleTask("data")
            .WithFile(
                AppPaths.Metadata,
                """
                {"dataTypes":[
                    {"id":"Model","appLogic":{"classRef":"Other.Model"}},
                    {"id":"model","taskId":"Task_1",/* model for the form */"appLogic":{"classRef":"TestModels.Root"}},
                ]}
                """
            )
            .WithFile(
                AppPaths.LayoutSets,
                """
                {"sets":[
                    {"id":"for\u006d","dataType":"model","tasks":["Task_1", "Task_1"]},
                ],"uiSettings":{/* keep */"compact":true}}
                """
            )
            .WithFile("App/ui/form/layouts/Page.json", """{"data":{"layout":[]}}""");

    /// <summary>A single task and the model bound to it, with the type spelled exactly as supplied.</summary>
    public static TestApp SingleTask(string taskType) =>
        Legacy.WithFile(
            AppPaths.Process,
            $"""
            <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:a="http://altinn.no/process">
              <process>
                <task id="Task_1">
                  <extensionElements>
                    <a:taskExtension><a:taskType>{new XText(taskType)}</a:taskType></a:taskExtension>
                  </extensionElements>
                </task>
              </process>
            </definitions>
            """
        );
}
