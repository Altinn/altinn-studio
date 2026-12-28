using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.ProcessEnd;

internal sealed class OnProcessEndedHook : IUnitOfWorkCommand
{
    public static string Key => "OnProcessEndedHook";

    public string GetKey() => Key;

    private readonly AppImplementationFactory _appImplementationFactory;

    public OnProcessEndedHook(IServiceProvider serviceProvider)
    {
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
    }

    public async Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext parameters)
    {
        List<IOnProcessEndedHandler> onProcessEndedHandlers = _appImplementationFactory
            .GetAll<IOnProcessEndedHandler>()
            .ToList();

        var hookParameters = new OnProcessEndedContext
        {
            InstanceDataMutator = parameters.InstanceDataMutator,
            CancellationToken = parameters.CancellationToken,
            WorkflowId = parameters.Payload.WorkflowId,
            StepId = parameters.Payload.StepId,
        };

        foreach (IOnProcessEndedHandler hook in onProcessEndedHandlers)
        {
            string name = hook.GetType().Name;
            try
            {
                HandlerResult result = await hook.Execute(hookParameters);
                switch (result)
                {
                    case SuccessfulHandlerResult:
                        continue;
                    case FailedHandlerResult failed:
                        return failed.Kind == FailureKind.Permanent
                            ? FailedWorkflowEngineCommandResult.Permanent(
                                $"{name}: {failed.ErrorMessage}",
                                exception: failed.Exception
                            )
                            : FailedWorkflowEngineCommandResult.Retryable(
                                $"{name}: {failed.ErrorMessage}",
                                exception: failed.Exception
                            );
                    default:
                        throw new InvalidOperationException(
                            $"Unexpected {nameof(HandlerResult)} type: {result.GetType().Name}"
                        );
                }
            }
            catch (Exception ex)
            {
                return FailedWorkflowEngineCommandResult.Retryable(ex, $"{name}: {ex.Message}");
            }
        }

        return new SuccessfulWorkflowEngineCommandResult();
    }
}
