using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Models.Process;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.WorkflowEngine;

internal sealed record ProcessNextWorkflowResult(
    Instance Instance,
    StorageVersionMetadata InstanceVersions,
    ProcessNextWorkflowFailure? Failure,
    // The wait released a committed chain that is parked (a deferring service task, or a Held receiver waiting for
    // its message), so the chain goes on after this result.
    bool Parked = false,
    // The workflow that creates an instance, when it failed or ran out of time before the instance was created.
    Guid? UnfinishedCreationWorkflowId = null
);

internal sealed record ProcessNextWorkflowFailure(WorkflowFailure WorkflowFailure, bool ProcessStateCommitted);
