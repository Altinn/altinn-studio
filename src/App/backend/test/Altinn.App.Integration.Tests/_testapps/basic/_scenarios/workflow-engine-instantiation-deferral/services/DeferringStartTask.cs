using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Microsoft.Extensions.DependencyInjection;
using TestApp.Shared;

namespace Altinn.App.Integration.Tests.Scenarios.WorkflowEngineInstantiationDeferral;

/// <summary>
/// A task type whose start stage defers once, for longer than the instantiation deadline leaves, then completes.
/// </summary>
public sealed class DeferringStartTask : IProcessTask
{
    public static readonly TimeSpan DeferDelay = TimeSpan.FromSeconds(65);

    private static int _runs;

    public string Type => "deferring-start";

    public void DefineStart(PipelineBuilder.Lifecycle pipeline) => pipeline.Stage(WaitForUpstream);

    private static Task<StageResult> WaitForUpstream(StageContext context)
    {
        int run = Interlocked.Increment(ref _runs);
        if (run == 1)
        {
            SnapshotLogger.LogInfo($"DeferringStart.Run{run}.Defer");
            return Task.FromResult(StageResult.Defer(DeferDelay, "scenario waits past the deadline"));
        }

        SnapshotLogger.LogInfo($"DeferringStart.Run{run}.Completed");
        return Task.FromResult(StageResult.Completed());
    }
}

public static class ServiceRegistration
{
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<IProcessTask, DeferringStartTask>();
    }
}
