using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.WorkflowEngine.Models;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine.Commands;

internal sealed record SnapshotCommandContext
{
    public required Instance Instance { get; init; }
    public required WorkflowCallbackStateCarry StateCarry { get; init; }
    public required AppIdentifier AppId { get; init; }
    public required InstanceIdentifier InstanceId { get; init; }
    public required Actor Actor { get; init; }
    public required AppCallbackPayload Payload { get; init; }
    public required CancellationToken CancellationToken { get; init; }
}

internal struct UnitOfWorkCommandContext
{
    public AppIdentifier AppId { get; init; }
    public InstanceIdentifier InstanceId { get; init; }

    /// <summary>
    /// The unit of work the command reads and writes instance data through. <c>required</c> because a struct's
    /// fields default to <c>null</c> however non-nullable their type reads, so a construction site that forgets one
    /// would hand the command a <see cref="NullReferenceException"/> at first use instead of a compile error.
    /// </summary>
    public required IInstanceDataMutator InstanceDataMutator { get; init; }

    public CancellationToken CancellationToken { get; init; }

    /// <summary>
    /// The callback the engine sent. <c>required</c> for the reason given on
    /// <see cref="InstanceDataMutator"/>.
    /// </summary>
    public required AppCallbackPayload Payload { get; init; }

    /// <summary>
    /// The actor the callback acts for, from its token. <c>required</c> for the reason given on
    /// <see cref="InstanceDataMutator"/>.
    /// </summary>
    public required Actor Actor { get; init; }

    /// <summary>
    /// The non-data bookkeeping this callback's state blob is carrying (today: the mailbox an external stage
    /// opened). Restored from the incoming blob before the command runs and written back into the outgoing one
    /// after it succeeds, so a command that ignores it forwards it intact. <c>required</c> for the reason given on
    /// <see cref="InstanceDataMutator"/>.
    /// </summary>
    public required WorkflowCallbackStateCarry StateCarry { get; init; }
}
