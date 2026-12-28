using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features.Process;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

#nullable enable

namespace Altinn.App.Integration.Tests.Scenarios.WorkflowEngineStepRerun;

public sealed class DecidesOnceServiceTask(IHttpContextAccessor accessor) : IServiceTask
{
    private int _runs;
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

    private Task<ServiceTaskResult> Decide(StageContext context, ReplyAddress address)
    {
        int run = Interlocked.Increment(ref _runs);
        Instance instance = context.InstanceDataMutator.Instance;
        instance.DataValues ??= [];
        instance.DataValues[DecidedByKey] = $"run-{run}";

        if (run == 1)
        {
            var httpContext =
                accessor.HttpContext ?? throw new InvalidOperationException("The callback has no HTTP context.");
            httpContext.Items[typeof(LoseAnswerFilter)] = true;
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

// Lose the response only after the callback committed and enqueued its successor.
public sealed class LoseAnswerFilter : IActionFilter
{
    public void OnActionExecuting(ActionExecutingContext context) { }

    public void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Result is OkObjectResult && context.HttpContext.Items.ContainsKey(typeof(LoseAnswerFilter)))
        {
            SnapshotLogger.LogInfo("StepRerun.AnswerLost");
            context.Result = new StatusCodeResult(StatusCodes.Status500InternalServerError);
        }
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<IServiceTask, DecidesOnceServiceTask>();
        services.Configure<MvcOptions>(options => options.Filters.Add(new LoseAnswerFilter()));
    }
}
