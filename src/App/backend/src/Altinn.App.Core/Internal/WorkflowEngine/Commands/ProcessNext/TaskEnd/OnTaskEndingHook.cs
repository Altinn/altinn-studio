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

        try
        {
            foreach (IOnTaskEndingHandler hook in applicableHooks)
            {
                HandlerResult result = await hook.Execute(hookParameters);
                switch (result)
                {
                    case SuccessfulHandlerResult:
                        continue;
                    case FailedHandlerResult failed:
                        return failed.Kind == FailureKind.Permanent
                            ? FailedWorkflowEngineCommandResult.Permanent(failed.ErrorMessage)
                            : FailedWorkflowEngineCommandResult.Retryable(failed.ErrorMessage);
                    default:
                        throw new InvalidOperationException(
                            $"Unexpected {nameof(HandlerResult)} type: {result.GetType().Name}"
                        );
                }
            }

            return new SuccessfulWorkflowEngineCommandResult();
        }
        catch (Exception ex)
        {
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }
}
