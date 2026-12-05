using System;
using System.Linq;
using System.Text;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

#nullable enable

namespace Altinn.App.Integration.Tests.Scenarios.WorkflowEngineStepRerun;

/// <summary>
/// A task type whose start pipeline has two stages. "StoreFiles" saves two files and completes. "ReplaceAndRemove"
/// reads both, replaces one and removes the other. After that stage's first run has saved, the scenario answers the
/// engine with a deferral, as an attempt that overlapped the committed one would. The re-check after it is not flagged,
/// runs the stage with the state the first run got, and meets files Storage no longer has as that state lists them.
/// </summary>
public sealed class RerunAfterSaveTask : IProcessTask
{
    public const string AttachmentDataType = "attachment";
    public const string ReplacedFilename = "replaced.txt";
    public const string RemovedFilename = "removed.txt";

    public string Type => "rerun-after-save";

    public void DefineStart(PipelineBuilder.Lifecycle pipeline) =>
        pipeline
            .Stage(StoreFiles)
            .Stage(
                ReplaceAndRemove,
                // A short constant backoff, capped so that a regression fails the test fast.
                new ProcessStepOptions
                {
                    RetryStrategy = ProcessStepRetryStrategy.Constant(TimeSpan.FromSeconds(1), maxRetries: 3),
                }
            );

    private static Task<StageResult> StoreFiles(StageContext context)
    {
        IInstanceDataMutator data = context.InstanceDataMutator;
        data.AddBinaryDataElement(AttachmentDataType, "text/plain", ReplacedFilename, "replaced-v1"u8.ToArray());
        data.AddBinaryDataElement(AttachmentDataType, "text/plain", RemovedFilename, "removed-v1"u8.ToArray());
        SnapshotLogger.LogInfo($"StepRerun.StoreFiles.Run{StepRerunState.NextStoreFilesRun()}.Completed");
        return Task.FromResult(StageResult.Completed());
    }

    private static async Task<StageResult> ReplaceAndRemove(StageContext context)
    {
        int run = StepRerunState.NextReplaceAndRemoveRun();
        SnapshotLogger.LogInfo($"StepRerun.ReplaceAndRemove.Run{run}.Started");
        IInstanceDataMutator data = context.InstanceDataMutator;
        DataElement replaced = data.Instance.Data.Single(element => element.Filename == ReplacedFilename);
        DataElement removed = data.Instance.Data.Single(element => element.Filename == RemovedFilename);
        string replacedContent = Encoding.UTF8.GetString((await data.GetBinaryData(replaced)).ToArray());
        string removedContent = Encoding.UTF8.GetString((await data.GetBinaryData(removed)).ToArray());

        data.UpdateBinaryDataElement(replaced, "text/plain", "replaced-v2"u8.ToArray());
        data.RemoveDataElement(removed);

        if (run == 1)
        {
            AnswerReplacement.AnswerThisAsADeferral();
        }

        SnapshotLogger.LogInfo($"StepRerun.ReplaceAndRemove.Run{run}.Read:{replacedContent}+{removedContent}");
        return StageResult.Completed();
    }
}

/// <summary>
/// Replaces the answer of a callback that asked for it, after the callback has saved to Storage and built its answer:
/// with a 500, which is what the engine sees when the answer is lost on the way, or with a deferral that echoes the
/// incoming state, which is what the engine sees when an attempt that overlapped the committed one deferred.
/// </summary>
public sealed class ReplaceAnswerFilter : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        AnswerReplacement.Marker marker = AnswerReplacement.Begin();
        context.ActionArguments.TryGetValue("payload", out object? payload);
        ActionExecutedContext executed = await next();
        if (executed.Result is not OkObjectResult)
        {
            return;
        }

        if (marker.Lose)
        {
            SnapshotLogger.LogInfo("StepRerun.AnswerLost");
            executed.Result = new StatusCodeResult(StatusCodes.Status500InternalServerError);
        }
        else if (marker.AnswerAsADeferral && payload is AppCallbackPayload { State: { } incomingState })
        {
            SnapshotLogger.LogInfo("StepRerun.AnswerDeferred");
            executed.Result = new JsonResult(
                new DeferredAnswer(incomingState, new DeferredAnswer.Deferral(TimeSpan.FromSeconds(1), "overlap"))
            );
        }
    }

    /// <summary>
    /// The deferral answer of a callback, with the wire names of the app's own response, which this app cannot
    /// reference.
    /// </summary>
    private sealed record DeferredAnswer(
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("defer")] DeferredAnswer.Deferral Defer
    )
    {
        public sealed record Deferral(
            [property: JsonPropertyName("delay")] TimeSpan Delay,
            [property: JsonPropertyName("reason")] string Reason
        );
    }
}

internal static class AnswerReplacement
{
    private static readonly AsyncLocal<Marker?> _current = new();

    public static Marker Begin()
    {
        var marker = new Marker();
        _current.Value = marker;
        return marker;
    }

    public static void LoseThisAnswer()
    {
        if (_current.Value is { } marker)
        {
            marker.Lose = true;
        }
    }

    public static void AnswerThisAsADeferral()
    {
        if (_current.Value is { } marker)
        {
            marker.AnswerAsADeferral = true;
        }
    }

    internal sealed class Marker
    {
        public bool Lose { get; set; }

        public bool AnswerAsADeferral { get; set; }
    }
}

internal static class StepRerunState
{
    private static int _storeFilesRuns;
    private static int _replaceAndRemoveRuns;
    private static int _decideRuns;

    /// <summary>The run number of this call of the stage, counted from one.</summary>
    public static int NextStoreFilesRun() => Interlocked.Increment(ref _storeFilesRuns);

    /// <summary>The run number of this call of the stage, counted from one.</summary>
    public static int NextReplaceAndRemoveRun() => Interlocked.Increment(ref _replaceAndRemoveRuns);

    /// <summary>The run number of this call of the stage, counted from one.</summary>
    public static int NextDecideRun() => Interlocked.Increment(ref _decideRuns);

    public static void Reset()
    {
        Interlocked.Exchange(ref _storeFilesRuns, 0);
        Interlocked.Exchange(ref _replaceAndRemoveRuns, 0);
        Interlocked.Exchange(ref _decideRuns, 0);
    }
}

public sealed class StepRerunEndpoints : IEndpointConfigurator
{
    public void ConfigureEndpoints(WebApplication app)
    {
        app.MapPost(
            "/test/workflow-engine-step-rerun/reset",
            () =>
            {
                StepRerunState.Reset();
                return Results.Ok();
            }
        );
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<IProcessTask, RerunAfterSaveTask>();
        services.AddTransient<IServiceTask, DecidesOnceServiceTask>();
        services.AddSingleton<IEndpointConfigurator, StepRerunEndpoints>();
        services.Configure<MvcOptions>(options => options.Filters.Add(new ReplaceAnswerFilter()));
    }
}
