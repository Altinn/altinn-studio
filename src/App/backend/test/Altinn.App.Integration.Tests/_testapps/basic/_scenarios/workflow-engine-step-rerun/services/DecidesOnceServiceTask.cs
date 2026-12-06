using System;
using System.Threading.Tasks;
using Altinn.App.Core.Features.Process;
using Altinn.Platform.Storage.Interface.Models;
using TestApp.Shared;

#nullable enable

namespace Altinn.App.Integration.Tests.Scenarios.WorkflowEngineStepRerun;

/// <summary>
/// A service task with one external stage whose send would decide differently on a second run. The first run ends the
/// task, and the scenario loses its answer after the save. A second run would only complete the send, which on its own
/// would start a receive workflow on the reply address that the first run closed. Each run records itself in the
/// instance's data values, so Storage shows whose save it kept.
/// </summary>
public sealed class DecidesOnceServiceTask : IServiceTask
{
    public const string ServiceTaskType = "rerun-result";
    public const string DecidedByKey = "decidedBy";

    public string Type => ServiceTaskType;

    public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
        pipeline.ExternalStage(
            Decide,
            Unexpected,
            timeout: TimeSpan.FromMinutes(20),
            onTimeout: UnexpectedTimeout,
            // A short constant backoff, capped so that a regression fails the test fast.
            options: new ProcessStepOptions
            {
                RetryStrategy = ProcessStepRetryStrategy.Constant(TimeSpan.FromSeconds(1), maxRetries: 3),
            }
        );

    private static Task<ServiceTaskResult> Decide(StageContext context, ReplyAddress address)
    {
        int run = StepRerunState.NextDecideRun();
        Instance instance = context.InstanceDataMutator.Instance;
        instance.DataValues ??= [];
        instance.DataValues[DecidedByKey] = $"run-{run}";

        if (run == 1)
        {
            AnswerReplacement.LoseThisAnswer();
            SnapshotLogger.LogInfo("StepRerun.Decide.Run1.EndedTheTask");
            return Task.FromResult(ServiceTaskResult.EndTask());
        }

        SnapshotLogger.LogInfo($"StepRerun.Decide.Run{run}.Completed");
        return Task.FromResult(ServiceTaskResult.Completed());
    }

    private static Task<ServiceTaskReplyResult> Unexpected(StageContext context, ServiceTaskReply reply)
    {
        SnapshotLogger.LogInfo("StepRerun.Decide.UnexpectedMessage");
        return Task.FromResult(ServiceTaskReplyResult.FailedPermanent("No message is sent."));
    }

    private static Task<ServiceTaskResult> UnexpectedTimeout(StageContext context)
    {
        SnapshotLogger.LogInfo("StepRerun.Decide.UnexpectedTimeout");
        return Task.FromResult(ServiceTaskResult.FailedPermanent("The reply address is never waited on."));
    }
}
