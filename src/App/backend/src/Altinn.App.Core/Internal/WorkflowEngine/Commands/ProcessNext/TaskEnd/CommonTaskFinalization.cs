using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Data;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskEnd;

/// <summary>
/// Makes the ending task's form data final in the workflow, for a transition whose request did not: one a service task
/// starts when it ends, or one an earlier app version enqueued.
/// </summary>
internal sealed class CommonTaskFinalization : IWorkflowEngineCommand
{
    public static string Key => "CommonTaskFinalization";

    public string GetKey() => Key;

    private readonly TaskFormDataFinalizer _finalizer;

    public CommonTaskFinalization(TaskFormDataFinalizer finalizer)
    {
        _finalizer = finalizer;
    }

    public async Task<WorkflowEngineCommandResult> Execute(WorkflowEngineCommandContext parameters)
    {
        IInstanceDataMutator dataMutator = parameters.InstanceDataMutator;
        Instance instance = dataMutator.Instance;
        string taskId = instance.Process.CurrentTask.ElementId;

        try
        {
            await _finalizer.Finalize(dataMutator, taskId);
            return new SuccessfulWorkflowEngineCommandResult();
        }
        catch (Exception ex)
        {
            return FailedWorkflowEngineCommandResult.Retryable(ex);
        }
    }
}
