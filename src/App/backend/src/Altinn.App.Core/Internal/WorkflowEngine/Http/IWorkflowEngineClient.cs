using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;

namespace Altinn.App.Core.Internal.WorkflowEngine.Http;

/// <summary>
/// HTTP client for communicating with the Workflow Engine service.
/// </summary>
internal interface IWorkflowEngineClient
{
    /// <summary>
    /// Enqueues one or more workflows via HTTP.
    /// </summary>
    /// <param name="ns">Namespace (URL path segment, e.g. "org/app")</param>
    /// <param name="idempotencyKey">Idempotency key sent via HTTP header</param>
    /// <param name="collectionKey">Optional collection key sent via HTTP header</param>
    /// <param name="request">The WorkflowEnqueueRequest body to send</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<WorkflowEnqueueResponse.Accepted> EnqueueWorkflows(
        string ns,
        string idempotencyKey,
        string? collectionKey,
        WorkflowEnqueueRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets a workflow collection by key.
    /// Returns <see langword="null"/> when the collection does not exist.
    /// </summary>
    Task<WorkflowCollectionDetailResponse?> GetCollection(
        string ns,
        string key,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// One attempt at a workflow collection's event stream: its snapshots as the engine sends them, until the engine
    /// ends the stream once the collection has settled (<c>until=Settled</c>). An unsuccessful status throws
    /// <see cref="HttpRequestException"/> carrying it, before any snapshot.
    /// </summary>
    IAsyncEnumerable<WorkflowCollectionDetailResponse> StreamCollectionEvents(
        string ns,
        string key,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets a workflow with its dependencies by database ID.
    /// Returns <see langword="null"/> when the workflow does not exist in the namespace.
    /// </summary>
    Task<WorkflowStatusResponse?> GetWorkflow(
        string ns,
        Guid workflowId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Lists workflows, optionally filtered by collection key, labels, and statuses.
    /// Returns an empty list when no workflows match.
    /// </summary>
    /// <param name="ns">Namespace (URL path segment)</param>
    /// <param name="collectionKey">Optional collection key to filter by</param>
    /// <param name="labels">Optional label filters (key-value pairs)</param>
    /// <param name="statuses">Optional workflow statuses to filter by</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<IReadOnlyList<WorkflowStatusResponse>> ListWorkflows(
        string ns,
        string? collectionKey = null,
        Dictionary<string, string>? labels = null,
        IReadOnlyList<PersistentItemStatus>? statuses = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Requests cancellation of a workflow. Idempotent — repeated calls return the same result.
    /// </summary>
    /// <param name="ns">Namespace (URL path segment)</param>
    /// <param name="workflowId">The workflow database ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<CancelWorkflowResponse> CancelWorkflow(
        string ns,
        Guid workflowId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Resumes a terminal workflow (failed, canceled, dependency-failed) for re-processing.
    /// </summary>
    /// <param name="ns">Namespace (URL path segment)</param>
    /// <param name="workflowId">The workflow database ID</param>
    /// <param name="cascade">Whether to also resume dependent workflows</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<ResumeWorkflowResponse> ResumeWorkflow(
        string ns,
        Guid workflowId,
        bool cascade = false,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Writes off an unsuccessful terminal workflow (failed, canceled or dependency-failed), so that it no longer
    /// counts as a failure. Idempotent: a repeat returns the original result.
    /// </summary>
    /// <param name="ns">Namespace (URL path segment)</param>
    /// <param name="workflowId">The workflow database ID</param>
    /// <param name="cancellationToken">Cancellation token</param>
    Task<AbandonWorkflowResponse> AbandonWorkflow(
        string ns,
        Guid workflowId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Mints a mailbox, idempotent on <see cref="MailboxCreateRequest.IdempotencyKey"/> within the namespace —
    /// a retried step is handed the address it already published.
    /// </summary>
    /// <returns>
    /// <see cref="MailboxMintResult.Minted"/>, or <see cref="MailboxMintResult.Rejected"/> when the engine
    /// refused the request as invalid. Every other unsuccessful status throws.
    /// </returns>
    Task<MailboxMintResult> MintMailbox(
        string ns,
        MailboxCreateRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>Closes a mailbox. Terminal and idempotent: a repeat close reports the original closure.</summary>
    /// <returns>
    /// The closed mailbox, or <see langword="null"/> on <c>404</c>. Every other unsuccessful status throws.
    /// </returns>
    Task<MailboxResponse?> CloseMailbox(string ns, Guid mailboxId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Delivers one message, idempotent on <see cref="MailboxDeliveryRequest.IdempotencyKey"/> within the
    /// mailbox.
    /// </summary>
    /// <returns>
    /// The engine's status (plus the delivery on <c>202</c>/<c>200</c>) as a value rather than an exception —
    /// each status means something different to the forwarding channel. Only a transport failure throws.
    /// </returns>
    Task<MailboxDeliveryResult> DeliverToMailbox(
        string ns,
        Guid mailboxId,
        MailboxDeliveryRequest request,
        CancellationToken cancellationToken = default
    );
}
