using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Models;

namespace Altinn.Studio.Designer.Services.Interfaces.Assistant;

/// <summary>
/// Sends the developer's commands for the assistant workflow in a chat thread, and writes the changes of the
/// assistant's answers into the developer's working copy.
/// Each method first checks that the developer can use the assistant in the repository and owns the thread.
/// </summary>
public interface IAssistantWorkflowService
{
    /// <summary>
    /// Sends the developer's message and its attachments to the assistant.
    /// The assistant starts a workflow in the thread.
    /// </summary>
    Task<AssistantWorkflowStatus> StartWorkflow(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        StartAssistantWorkflowRequest request,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Cancels the workflow that runs in the thread.
    /// </summary>
    Task<AssistantWorkflowStatus> CancelWorkflow(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Sends the developer's answer to a permission request from the workflow in the thread.
    /// </summary>
    Task<AssistantWorkflowStatus> RespondToPermission(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        string requestId,
        bool granted,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Writes the change set of an answer in the thread into the developer's working copy, and tells each tab of the
    /// developer that has the app open to read the app again.
    /// </summary>
    Task<AssistantChangesResult> ApplyChanges(
        AltinnRepoEditingContext editingContext,
        Guid threadId,
        ApplyAssistantChangesRequest request,
        CancellationToken cancellationToken
    );
}
