using System.Text.Json;
using Altinn.App.Core.Features.Process;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Base class for commands that require a typed payload.
/// Handles deserialization and validation of the payload before delegating to the typed Execute method.
/// </summary>
/// <typeparam name="TRequestPayload">The type of the request payload this command expects.</typeparam>
internal abstract class WorkflowEngineCommandBase<TRequestPayload> : IInstanceCommand
    where TRequestPayload : CommandRequestPayload
{
    public abstract string GetKey();

    /// <summary>
    /// The command's default per-step execution options (tier 2). Concrete payload commands override
    /// this to declare a non-default timeout or retry strategy; the base returns null so the engine's
    /// global defaults apply. This surfaces the <see cref="IWorkflowEngineCommand.DefaultStepOptions"/>
    /// interface member as a virtual so derived commands can override it.
    /// </summary>
    public virtual ProcessStepOptions? DefaultStepOptions => null;

    Task<WorkflowEngineCommandResult> IInstanceCommand.Execute(WorkflowEngineCommandContext context) =>
        CommandExecution.WithPayload(GetKey(), () => ResolvePayload(context), payload => Execute(context, payload));

    Task<WorkflowEngineCommandResult> IInstanceCommand.FollowCommittedRun(WorkflowEngineCommandContext context) =>
        CommandExecution.WithPayload(
            GetKey(),
            () => ResolvePayload(context),
            payload => FollowCommittedRun(context, payload)
        );

    protected virtual TRequestPayload? ResolvePayload(WorkflowEngineCommandContext context) =>
        CommandPayloadSerializer.Deserialize<CommandRequestPayload>(context.Payload.Payload) is TRequestPayload payload
            ? payload
            : null;

    public abstract Task<WorkflowEngineCommandResult> Execute(
        WorkflowEngineCommandContext context,
        TRequestPayload payload
    );

    /// <inheritdoc cref="IInstanceCommand.FollowCommittedRun"/>
    public virtual Task<WorkflowEngineCommandResult> FollowCommittedRun(
        WorkflowEngineCommandContext context,
        TRequestPayload payload
    ) => Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
}

internal static class CommandExecution
{
    public static Task<WorkflowEngineCommandResult> WithPayload<TPayload>(
        string commandKey,
        Func<TPayload?> resolve,
        Func<TPayload, Task<WorkflowEngineCommandResult>> run
    )
        where TPayload : CommandRequestPayload
    {
        TPayload? payload;
        try
        {
            payload = resolve();
        }
        catch (JsonException)
        {
            payload = null;
        }
        catch (NotSupportedException)
        {
            payload = null;
        }

        if (payload is null)
        {
            return Task.FromResult<WorkflowEngineCommandResult>(
                FailedWorkflowEngineCommandResult.Permanent(
                    $"{commandKey} payload is missing or invalid",
                    "InvalidPayloadException"
                )
            );
        }

        return run(payload);
    }
}
