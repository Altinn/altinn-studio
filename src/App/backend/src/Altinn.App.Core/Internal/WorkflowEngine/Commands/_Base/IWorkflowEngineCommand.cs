using Altinn.App.Core.Features.Process;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

/// <summary>
/// Represents a command that can be executed by the workflow engine.
/// </summary>
/// <remarks>
/// <strong>IMPORTANT: All implementations MUST be idempotent - commands may be retried on failure.</strong>
/// </remarks>
internal interface IWorkflowEngineCommand
{
    string GetKey();

    /// <summary>
    /// The command's default per-step execution options (timeout / retry strategy). This is the middle
    /// resolution tier: it overrides the engine's global defaults but is itself overridden by the options the
    /// step's handler or pipeline item declared. Null (the default) means
    /// the command has no opinion and the engine's global defaults apply.
    /// </summary>
    ProcessStepOptions? DefaultStepOptions => null;
}

/// <summary>
/// Can stage changes for the callback to save in Storage.
/// </summary>
internal interface IUnitOfWorkCommand : IWorkflowEngineCommand
{
    Task<WorkflowEngineCommandResult> Execute(UnitOfWorkCommandContext context);

    /// <summary>
    /// What follows when an earlier run committed the step's save, without running the handler again: success, unless
    /// the save carries a verdict to go on from (<see cref="CommittedRunWorkflowEngineCommandResult"/>).
    /// </summary>
    Task<WorkflowEngineCommandResult> FollowCommittedRun(UnitOfWorkCommandContext context) =>
        Task.FromResult<WorkflowEngineCommandResult>(new SuccessfulWorkflowEngineCommandResult());
}

/// <summary>
/// Runs from verified callback state without a unit of work or Storage access.
/// Return plain success or failure, or defer a callback this pod cannot read. Only changes to the carry survive a
/// successful run.
/// </summary>
internal interface ISnapshotCommand : IWorkflowEngineCommand
{
    static abstract string Key { get; }

    Task<WorkflowEngineCommandResult> Execute(SnapshotCommandContext context);
}

internal interface ISnapshotCommand<TPayload> : ISnapshotCommand
    where TPayload : CommandRequestPayload
{
    Task<WorkflowEngineCommandResult> ISnapshotCommand.Execute(SnapshotCommandContext context) =>
        CommandExecution.WithPayload(
            GetKey(),
            context.Payload,
            () => CommandPayloadSerializer.Deserialize<CommandRequestPayload>(context.Payload.Payload) as TPayload,
            payload => Execute(context, payload)
        );

    Task<WorkflowEngineCommandResult> Execute(SnapshotCommandContext context, TPayload payload);
}
