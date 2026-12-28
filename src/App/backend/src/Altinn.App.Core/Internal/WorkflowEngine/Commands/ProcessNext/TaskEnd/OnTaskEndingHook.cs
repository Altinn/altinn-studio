using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

internal sealed class OnTaskEndingHook : IUnitOfWorkCommand
{
    public static string Key => "OnTaskEndingHook";

    public string GetKey() => Key;

    private readonly AppImplementationFactory _appImplementationFactory;

    public OnTaskEndingHook(IServiceProvider serviceProvider)
    {
        _appImplementationFactory = serviceProvider.GetRequiredService<AppImplementationFactory>();
    }

    public async Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext parameters)
    {
        IInstanceDataMutator dataMutator = parameters.InstanceDataMutator;
        string taskId = dataMutator.Instance.Process?.CurrentTask?.ElementId ?? string.Empty;

        IEnumerable<IOnTaskEndingHandler> hooks = _appImplementationFactory.GetAll<IOnTaskEndingHandler>();
        List<IOnTaskEndingHandler> applicableHooks = hooks.Where(h => h.ShouldRunForTask(taskId)).ToList();

        var hookParameters = new OnTaskEndingContext
        {
            TaskId = taskId,
            InstanceDataMutator = dataMutator,
            CancellationToken = parameters.CancellationToken,
            WorkflowId = parameters.Payload.WorkflowId,
            StepId = parameters.Payload.StepId,
        };

        foreach (IOnTaskEndingHandler hook in applicableHooks)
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
