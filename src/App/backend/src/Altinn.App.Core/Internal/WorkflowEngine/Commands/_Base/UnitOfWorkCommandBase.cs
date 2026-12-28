using System.Text.Json;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Base class for unit-of-work commands that require a typed payload.
/// Handles deserialization and validation of the payload before delegating to the typed Execute method.
/// </summary>
/// <typeparam name="TRequestPayload">The type of the request payload this command expects.</typeparam>
internal abstract class UnitOfWorkCommandBase<TRequestPayload> : IUnitOfWorkCommand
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

    Task<WorkflowEngineCommandResult> IUnitOfWorkCommand.Execute(UnitOfWorkCommandContext context) =>
        CommandExecution.WithPayload(
            GetKey(),
            context.Payload,
            () => ResolvePayload(context),
            payload => Execute(context, payload)
        );

    Task<WorkflowEngineCommandResult> IUnitOfWorkCommand.FollowCommittedRun(UnitOfWorkCommandContext context) =>
        CommandExecution.WithPayload(
            GetKey(),
            context.Payload,
            () => ResolvePayload(context),
            payload => FollowCommittedRun(context, payload)
        );

    protected virtual TRequestPayload? ResolvePayload(UnitOfWorkCommandContext context) =>
        CommandPayloadSerializer.Deserialize<CommandRequestPayload>(context.Payload.Payload) is TRequestPayload payload
            ? payload
            : null;

    public abstract Task<WorkflowEngineCommandResult> Execute(
        UnitOfWorkCommandContext context,
        TRequestPayload payload
    );

    /// <inheritdoc cref="IUnitOfWorkCommand.FollowCommittedRun"/>
    public virtual Task<WorkflowEngineCommandResult> FollowCommittedRun(
        UnitOfWorkCommandContext context,
        TRequestPayload payload
    ) => Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
}

internal static class CommandExecution
{
    public static Task<WorkflowEngineCommandResult> WithPayload<TPayload>(
        string commandKey,
        AppCallbackPayload callback,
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
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return Task.FromResult<WorkflowEngineCommandResult>(
                UnreadableCallback.Defer(callback, $"This pod cannot read the {commandKey} payload: {ex.Message}")
            );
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
