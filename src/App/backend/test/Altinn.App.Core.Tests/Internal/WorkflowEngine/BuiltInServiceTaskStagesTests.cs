using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Altinn.App.Core.Features.Process;
using Altinn.App.Tests.Common.Utils;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class BuiltInServiceTaskStagesTests
{
    /// <summary>
    /// The stages of every built-in service task, as the first version with stages had them. Never change an entry:
    /// add a new built-in service task's stages when it is added.
    /// </summary>
    private const string Frozen = """
        {
          "eFormidling": [
            { "kind": "stage", "runs": "Send shipment" },
            { "kind": "stage", "runs": "Await delivery" }
          ],
          "pdf": [{ "kind": "stage", "runs": null }],
          "subformPdf": [{ "kind": "stage", "runs": null }]
        }
        """;

    /// <summary>
    /// During a deploy, and after a rollback, a step that one version of the app enqueued runs on another. It names
    /// its stage by position, and when it runs again after the first pod's answer was lost, the number of stages
    /// decides whether another stage or the next process step follows. So the stages of a built-in service task
    /// never change, and a built-in service task is never removed. New behavior comes as a new command or service
    /// task.
    /// </summary>
    [Fact]
    public void BuiltInServiceTasks_KeepTheirStages()
    {
        JsonObject frozen = Assert.IsType<JsonObject>(JsonNode.Parse(Frozen));
        JsonObject current = BuiltInServiceTaskStages();

        foreach ((string taskType, JsonNode? stages) in current)
        {
            Assert.True(
                frozen.TryGetPropertyValue(taskType, out JsonNode? frozenStages),
                $"The built-in service task '{taskType}' is new. Add its stages, {stages?.ToJsonString()}, to {nameof(Frozen)}: from then on they do not change."
            );
            Assert.True(
                JsonNode.DeepEquals(frozenStages, stages),
                $"""
                The stages of the built-in service task '{taskType}' were {frozenStages?.ToJsonString()} and are {stages?.ToJsonString()} now.
                Steps that another version of the app enqueued run on this one and find their stage by position, so the stages of a built-in service task do not change.
                Add new behavior as a new command or service task, and leave {nameof(Frozen)} as it is.
                """
            );
        }

        foreach ((string taskType, _) in frozen)
        {
            Assert.True(
                current.ContainsKey(taskType),
                $"The built-in service task '{taskType}' is gone. Steps that another version of the app enqueued may still run it, so it stays."
            );
        }
    }

    private static JsonObject BuiltInServiceTaskStages() =>
        new(
            typeof(IServiceTask)
                .Assembly.GetTypes()
                .Where(type =>
                    type is { IsClass: true, IsAbstract: false } && typeof(IServiceTask).IsAssignableFrom(type)
                )
                .Select(type =>
                    KeyValuePair.Create(
                        ((IServiceTask)RuntimeHelpers.GetUninitializedObject(type)).Type,
                        (JsonNode?)ServiceTaskPipelineShape.Describe(type)
                    )
                )
                .OrderBy(task => task.Key, StringComparer.Ordinal)
        );
}
