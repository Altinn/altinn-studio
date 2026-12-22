using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;

internal sealed class OnTaskStartingHook : IUnitOfWorkCommand
{
    public static string Key => "OnTaskStartingHook";

    public string GetKey() => Key;

    private readonly AppImplementationFactory _appImplementationFactory;

    public OnTaskStartingHook(IServiceProvider serviceProvider)
    {
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
    }

    public async Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext parameters)
    {
        IInstanceDataMutator dataMutator = parameters.InstanceDataMutator;
        string taskId = dataMutator.Instance.Process?.CurrentTask?.ElementId ?? string.Empty;

        IEnumerable<IOnTaskStartingHandler> hooks = _appImplementationFactory.GetAll<IOnTaskStartingHandler>();
        List<IOnTaskStartingHandler> applicableHooks = hooks.Where(h => h.ShouldRunForTask(taskId)).ToList();

        var hookParameters = new OnTaskStartingContext
        {
            TaskId = taskId,
            InstanceDataMutator = dataMutator,
            CancellationToken = parameters.CancellationToken,
            WorkflowId = parameters.Payload.WorkflowId,
            StepId = parameters.Payload.StepId,
        };

        foreach (IOnTaskStartingHandler hook in applicableHooks)
        {
            string name = hook.GetType().Name;
            try
            {
                HandlerResult handlerResult = await hook.Execute(hookParameters);
                switch (handlerResult)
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
                            $"Unexpected {nameof(HandlerResult)} type: {handlerResult.GetType().Name}"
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
