using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Altinn.App.Core.Features.Process;

namespace Altinn.App.Tests.Common.Utils;

/// <summary>
/// The shape of a built-in service task's pipeline, for the snapshots that guard the workflow contract. A step names
/// its pipeline item by position, so a pod runs whatever its own version has at that position. Inserting, removing
/// or reordering a stage changes this shape, and an older pod would run the wrong stage.
/// </summary>
public static class ServiceTaskPipelineShape
{
    /// <summary>
    /// Each item in order: its kind and the names of the methods it runs.
    /// </summary>
    /// <param name="serviceTaskType">
    /// A built-in service task. It is created without its constructor, since composing a pipeline only binds the
    /// task's methods.
    /// </param>
    public static JsonArray Describe(Type serviceTaskType)
    {
        var task = (IServiceTask)RuntimeHelpers.GetUninitializedObject(serviceTaskType);
        var builder = new PipelineBuilder.ServiceTask();
        task.DefineExecute(builder);

        return new JsonArray([
            .. builder
                .ToPipeline()
                .Items.Select(item =>
                    (JsonNode)(
                        item switch
                        {
                            ServiceTaskItem.Stage stage => new JsonObject
                            {
                                ["kind"] = "stage",
                                ["runs"] = stage.DisplayName,
                            },
                            ServiceTaskItem.ExternalStage external => new JsonObject
                            {
                                ["kind"] = "externalStage",
                                ["sends"] = external.DisplayName,
                                ["handlesReplies"] = external.ReplyDisplayName,
                                ["hasTimeoutHandler"] = external.OnTimeout is not null,
                            },
                            _ => throw new InvalidOperationException(
                                $"{item.GetType().Name} is a pipeline item this description does not know."
                            ),
                        }
                    )
                ),
        ]);
    }
}
