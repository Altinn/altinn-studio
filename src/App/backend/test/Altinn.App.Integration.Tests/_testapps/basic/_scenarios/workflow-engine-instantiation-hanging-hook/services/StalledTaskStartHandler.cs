using System;
using System.Threading.Tasks;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Integration.Tests.Scenarios.WorkflowEngineInstantiationHangingHook;

/// <summary>
/// Hangs the start of the first task. It ignores cancellation, so only the limit on an attempt ends the step.
/// </summary>
public sealed class StalledTaskStartHandler : IOnTaskStartingHandler
{
    /// <inheritdoc />
    public bool ShouldRunForTask(string taskId) => taskId == "Task_1";

    /// <inheritdoc />
    public async Task<HandlerResult> Execute(OnTaskStartingContext context)
    {
        await Task.Delay(TimeSpan.FromMinutes(5));
        return HandlerResult.Success();
    }
}

/// <summary>
/// Registers the services of the scenario.
/// </summary>
public static class ServiceRegistration
{
    /// <summary>
    /// Registers the hanging hook.
    /// </summary>
    public static void RegisterServices(IServiceCollection services)
    {
        services.AddTransient<IOnTaskStartingHandler, StalledTaskStartHandler>();
    }
}
