using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using WorkflowEngine.Core.Utils;
using WorkflowEngine.Data;
using WorkflowEngine.Data.Constants;
using WorkflowEngine.Data.Repository;
using WorkflowEngine.Models;
using WorkflowEngine.Models.Exceptions;
using WorkflowEngine.Models.Extensions;
using WorkflowEngine.Resilience;
using WorkflowEngine.Telemetry;
using WorkflowEngine.Telemetry.Extensions;

namespace WorkflowEngine.Core;

internal interface IEngine
{
    /// <summary>
    /// Enqueues one or more workflows for processing.
    /// </summary>
    Task<WorkflowEnqueueResponse> EnqueueWorkflow(
        WorkflowEnqueueRequest request,
        WorkflowRequestMetadata metadata,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Requests cancellation of a workflow. Coordinates DB flagging with in-memory CTS cancellation.
    /// </summary>
    Task<CancelWorkflowResult> CancelWorkflow(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Resumes a terminal workflow for re-processing. Optionally cascades to dependent
    /// workflows that are in DependencyFailed state.
    /// </summary>
    Task<ResumeWorkflowResult> ResumeWorkflow(
        Guid workflowId,
        string ns,
        bool cascade = false,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Resumes the failed workflows the request selects, up to its limit, with the dependents they left in
    /// DependencyFailed. Each selected workflow becomes runnable at its own instant when the request sets a pace.
    /// </summary>
    Task<ResumeFailedWorkflowsResult> ResumeFailedWorkflows(
        string ns,
        ResumeFailedWorkflowsRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Marks an unsuccessful terminal workflow as Abandoned, writing off its failure so it
    /// no longer condemns dependents evaluated after the marking.
    /// </summary>
    Task<AbandonWorkflowResult> AbandonWorkflow(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Clears the pending backoff of a parked workflow (Requeued or Waiting) so the processor picks
    /// it up immediately instead of when its timer elapses. Idempotent.
    /// </summary>
    Task<NudgeWorkflowResult> NudgeWorkflow(Guid workflowId, string ns, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fails a parked workflow (Requeued or Waiting) by caller decision, recording <paramref name="reason"/>
    /// as the parked step's final error entry. Compare-and-set: a workflow that is not parked is left alone.
    /// </summary>
    Task<FailWorkflowResult> FailWorkflow(
        Guid workflowId,
        string ns,
        string reason,
        CancellationToken cancellationToken = default
    );

    /// <summary>Mints a mailbox, idempotent on the caller's key within the namespace.</summary>
    Task<MailboxMintResult> MintMailbox(
        string ns,
        MailboxCreateRequest request,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Closes a mailbox for deliveries. Idempotent: an already-closed mailbox is reported as it stands.
    /// </summary>
    Task<MailboxCloseResult> CloseMailbox(Guid mailboxId, string ns, CancellationToken cancellationToken = default);

    /// <summary>Delivers one message, idempotent on the caller's key within the mailbox.</summary>
    Task<MailboxDeliveryResult> DeliverToMailbox(
        Guid mailboxId,
        string ns,
        MailboxDeliveryRequest request,
        CancellationToken cancellationToken = default
    );
}

/// <summary>
/// Provides engine status information for dashboard, health checks, and metrics.
/// </summary>
internal interface IEngineStatus
{
    /// <summary>
    /// Current engine health status flags.
    /// </summary>
    EngineHealthStatus Status { get; }

    /// <summary>
    /// Number of workflows currently being processed (active workers).
    /// </summary>
    int ActiveWorkerCount { get; }

    /// <summary>
    /// Maximum number of concurrent workers.
    /// </summary>
    int MaxWorkers { get; }

    /// <summary>
    /// Active (enqueued + processing) workflows in DB.
    /// Updated by <see cref="MetricsCollector"/> every <see cref="EngineSettings.MetricsCollectionInterval"/>.
    /// </summary>
    int ActiveWorkflowCount { get; }

    /// <summary>
    /// Scheduled workflows in DB (subset of active workflows).
    /// Updated by <see cref="MetricsCollector"/> every <see cref="EngineSettings.MetricsCollectionInterval"/>.
    /// </summary>
    int ScheduledWorkflowCount { get; }

    /// <summary>
    /// Failed workflows in DB.
    /// Updated by <see cref="MetricsCollector"/> every <see cref="EngineSettings.MetricsCollectionInterval"/>.
    /// </summary>
    int FailedWorkflowCount { get; }

    /// <summary>
    /// Updates workflow counts for dashboard, health checks, and metrics.
    /// </summary>
    void UpdateWorkflowCounts(int active, int scheduled, int failed);

    /// <summary>
    /// Signals that the database is unavailable (e.g. connection failures in the processing loop).
    /// </summary>
    void SetDatabaseUnavailable();

    /// <summary>
    /// Clears the database unavailable signal after a successful database operation.
    /// </summary>
    void ClearDatabaseUnavailable();
}

internal sealed class Engine(
    WorkflowWriteBuffer writeBuffer,
    MailboxMintBuffer mintBuffer,
    MailboxCloseBuffer closeBuffer,
    MailboxDeliveryBuffer deliveryBuffer,
    ICommandRegistry registry,
    IConcurrencyLimiter limiter,
    IEngineRepository repository,
    InFlightTracker tracker,
    AsyncSignal workflowSignal,
    TimeProvider timeProvider,
    IOptions<EngineSettings> engineSettings
) : IEngine, IEngineStatus
{
    private readonly EngineSettings _settings = engineSettings.Value;

    private volatile int _activeWorkflowCount;
    private volatile int _scheduledWorkflowCount;
    private volatile int _failedWorkflowCount;
    private volatile bool _databaseUnavailable;

    /// <inheritdoc/>
    public EngineHealthStatus Status
    {
        get
        {
            var status = EngineHealthStatus.Running;

            var threshold = _settings.Concurrency.BackpressureThreshold;
            if (threshold > 0 && _activeWorkflowCount >= threshold)
                status |= EngineHealthStatus.QueueFull;
            else
                status |= EngineHealthStatus.Healthy;

            if (_databaseUnavailable)
                status |= EngineHealthStatus.DatabaseUnavailable;

            return status;
        }
    }

    /// <inheritdoc/>
    public int ActiveWorkerCount => limiter.WorkerSlotStatus.Used;

    /// <inheritdoc/>
    public int MaxWorkers => limiter.WorkerSlotStatus.Total;

    /// <inheritdoc/>
    public int ActiveWorkflowCount => _activeWorkflowCount;

    /// <inheritdoc/>
    public int ScheduledWorkflowCount => _scheduledWorkflowCount;

    /// <inheritdoc/>
    public int FailedWorkflowCount => _failedWorkflowCount;

    /// <inheritdoc/>
    public void UpdateWorkflowCounts(int active, int scheduled, int failed)
    {
        _activeWorkflowCount = active;
        _scheduledWorkflowCount = scheduled;
        _failedWorkflowCount = failed;
    }

    /// <inheritdoc/>
    public void SetDatabaseUnavailable() => _databaseUnavailable = true;

    /// <inheritdoc/>
    public void ClearDatabaseUnavailable() => _databaseUnavailable = false;

    /// <inheritdoc/>
    public async Task<WorkflowEnqueueResponse> EnqueueWorkflow(
        WorkflowEnqueueRequest request,
        WorkflowRequestMetadata metadata,
        CancellationToken cancellationToken = default
    )
    {
        using var activity = Metrics.Source.StartActivity(
            "Engine.EnqueueWorkflow",
            tags:
            [
                (TelemetryAttributes.Namespace, metadata.Namespace),
                (TelemetryAttributes.RequestWorkflowCount, request.Workflows.Count),
            ]
        );

        // Validate input size limits before expensive graph validation or command deserialization
        var constraintResult = ValidateRequestConstraints(request, metadata);
        if (constraintResult is RequestConstraintValidationResult.Invalid constraintError)
        {
            activity?.Errored(errorType: "invalid", errorMessage: constraintError.Message);
            return new WorkflowEnqueueResponse.Rejected.Invalid(constraintError.Message);
        }

        try
        {
            ValidationUtils.ValidateWorkflowGraph(request.Workflows);
        }
        catch (ArgumentException ex)
        {
            activity?.Errored(ex);
            return new WorkflowEnqueueResponse.Rejected.Invalid(
                $"Invalid request. Workflow graph did not validate: {ex.Message}"
            );
        }

        // Validate command types and command-specific data before persistence
        var validationResult = ValidateCommands(request);
        if (validationResult is CommandValidationResult.Invalid error)
        {
            activity?.Errored(errorType: "invalid", errorMessage: error.Message);
            return new WorkflowEnqueueResponse.Rejected.Invalid(error.Message);
        }

        if (ActiveWorkflowCount >= _settings.Concurrency.BackpressureThreshold)
        {
            activity?.Errored(
                errorType: "at_capacity",
                errorMessage: "Engine has too many items in the queue, please try again later."
            );
            return new WorkflowEnqueueResponse.Rejected.AtCapacity(
                "Engine has too many items in the queue, please try again later."
            );
        }

        try
        {
            var hash = request.ComputeHash(metadata.CollectionKey);
            var outcome = await writeBuffer.Enqueue(request, metadata, hash, cancellationToken);

            // Decided inside the flush under the mailbox row lock, and carrying no workflow ids — which is why
            // they answer before the zip below.
            if (outcome.Status is BatchEnqueueResultStatus.MailboxNotFound)
            {
                activity?.Errored(errorType: "invalid", errorMessage: outcome.Message);
                return new WorkflowEnqueueResponse.Rejected.Invalid(outcome.Message ?? "Unknown mailbox.");
            }

            if (outcome.Status is BatchEnqueueResultStatus.MailboxLogFull)
            {
                activity?.Errored(errorType: "at_capacity", errorMessage: outcome.Message);
                return new WorkflowEnqueueResponse.Rejected.AtCapacity(
                    outcome.Message ?? "The mailbox's receivers log is full."
                );
            }

            // outcome.WorkflowIds is in request order (see EngineRepository.Writes.BatchEnqueueWorkflows)
            var results = request
                .Workflows.Zip(
                    outcome.WorkflowIds,
                    (req, id) =>
                        new WorkflowEnqueueResponse.WorkflowResult
                        {
                            Ref = req.Ref,
                            DatabaseId = id,
                            Namespace = metadata.Namespace,
                        }
                )
                .ToList();

            return outcome.Status switch
            {
                BatchEnqueueResultStatus.Created => new WorkflowEnqueueResponse.Accepted.Created(results),
                BatchEnqueueResultStatus.Duplicate => new WorkflowEnqueueResponse.Accepted.Existing(results),
                _ => throw new UnreachableException(),
            };
        }
        catch (IdempotencyConflictException)
        {
            activity?.Errored(
                errorType: "idempotency_conflict",
                errorMessage: $"Idempotency conflict for key '{metadata.IdempotencyKey}'"
            );
            return new WorkflowEnqueueResponse.Rejected.Duplicate(
                $"Idempotency conflict: the key '{metadata.IdempotencyKey}' was already used with a different request body or collection key."
            );
        }
        catch (InvalidWorkflowReferenceException ex)
        {
            activity?.Errored(ex);
            return new WorkflowEnqueueResponse.Rejected.Invalid(ex.Message);
        }
    }

    /// <inheritdoc/>
    public async Task<CancelWorkflowResult> CancelWorkflow(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        var now = timeProvider.GetUtcNow();
        var updated = await repository.RequestCancellation(workflowId, ns, now, cancellationToken);

        if (updated)
        {
            var canceledImmediately = tracker.TryCancel(workflowId);
            return new CancelWorkflowResult.Requested(workflowId, now, canceledImmediately);
        }

        // Not updated — either not found, already canceling, or already terminal
        var info = await repository.GetCancellationInfo(workflowId, ns, cancellationToken);

        if (info is null)
            return new CancelWorkflowResult.NotFound();

        if (info.CancellationRequestedAt is not null)
            return new CancelWorkflowResult.AlreadyRequested(workflowId, info.CancellationRequestedAt.Value);

        return new CancelWorkflowResult.TerminalState();
    }

    /// <inheritdoc/>
    public async Task<ResumeWorkflowResult> ResumeWorkflow(
        Guid workflowId,
        string ns,
        bool cascade = false,
        CancellationToken cancellationToken = default
    )
    {
        var now = timeProvider.GetUtcNow();
        var resumedIds = await repository.ResumeWorkflow(workflowId, ns, now, cascade, cancellationToken);

        if (resumedIds.Count > 0)
        {
            Metrics.WorkflowsResumed.Add(resumedIds.Count);
            workflowSignal.Signal();

            var cascadeResumed = resumedIds.Count > 1 ? resumedIds.Skip(1).ToList() : (IReadOnlyList<Guid>)[];
            return new ResumeWorkflowResult.Resumed(workflowId, now, cascadeResumed);
        }

        var status = await repository.GetWorkflowStatus(workflowId, ns, cancellationToken);
        if (status is null)
            return new ResumeWorkflowResult.NotFound();

        return new ResumeWorkflowResult.NotResumable(status.Value);
    }

    /// <inheritdoc/>
    public async Task<ResumeFailedWorkflowsResult> ResumeFailedWorkflows(
        string ns,
        ResumeFailedWorkflowsRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var now = timeProvider.GetUtcNow();

        var (selection, limit, problem) = ReadResumeFailedWorkflows(request, now);
        if (selection is null)
            return new ResumeFailedWorkflowsResult.Invalid(problem ?? "The request is invalid.");

        var interval = request.PerMinute is { } perMinute ? TimeSpan.FromMinutes(1) / perMinute : TimeSpan.Zero;
        var releaseFrom =
            request.ReleaseAfter is { } releaseAfter && releaseAfter + interval > now ? releaseAfter + interval : now;

        // No release is set further ahead than a releaseAfter may be, so the lastReleaseAt of one request is always
        // a releaseAfter the next one accepts.
        var withinHorizon = ReleasesWithinHorizon(limit, releaseFrom, interval, now);

        var result = await repository.ResumeFailedWorkflows(
            ns,
            selection,
            withinHorizon,
            resumedAt: now,
            releaseFrom,
            interval,
            cancellationToken
        );

        var resumedCount = result.Resumed.Count + result.CascadeResumed.Count;
        if (resumedCount > 0)
        {
            Metrics.WorkflowsResumed.Add(resumedCount);
            workflowSignal.Signal();
        }

        var stoppedAtHorizon = withinHorizon < limit && result.Resumed.Count == withinHorizon && result.Remaining > 0;

        return new ResumeFailedWorkflowsResult.Resumed(
            now,
            result.Resumed,
            result.CascadeResumed,
            result.LastReleaseAt,
            result.Remaining,
            ContinueAt: stoppedAtHorizon
                ? releaseFrom + withinHorizon * interval - ResumeFailedWorkflowsRequest.MaxReleaseDelay
                : null
        );
    }

    /// <summary>
    /// How many of <paramref name="limit"/> workflows a paced request can release without setting a release more
    /// than <see cref="ResumeFailedWorkflowsRequest.MaxReleaseDelay"/> ahead. All of them when no pace is set.
    /// </summary>
    private static int ReleasesWithinHorizon(
        int limit,
        DateTimeOffset releaseFrom,
        TimeSpan interval,
        DateTimeOffset now
    )
    {
        if (interval <= TimeSpan.Zero)
            return limit;

        var horizon = now + ResumeFailedWorkflowsRequest.MaxReleaseDelay;
        if (releaseFrom > horizon)
            return 0;

        var releases = (horizon - releaseFrom).Ticks / interval.Ticks + 1;
        return (int)Math.Min(limit, releases);
    }

    // PostgreSQL counts a text's length in characters and .NET in UTF-16 code units, where a character outside the
    // basic plane is two. A length the database cut a text to is therefore measured in characters here too.
    private static bool IsLongerThan(string text, int characters)
    {
        if (text.Length <= characters)
            return false;

        var count = 0;
        foreach (var _ in text.EnumerateRunes())
            count++;

        return count > characters;
    }

    /// <summary>
    /// Reads the selection and limit out of a bulk resume request. Without a selection, the problem says what is
    /// wrong with the request.
    /// </summary>
    private static (WorkflowFailureSelection? Selection, int Limit, string? Problem) ReadResumeFailedWorkflows(
        ResumeFailedWorkflowsRequest request,
        DateTimeOffset now
    )
    {
        static (WorkflowFailureSelection?, int, string?) Refuse(string problem) => (null, 0, problem);

        if (string.IsNullOrWhiteSpace(request.StepOperationId))
            return Refuse("stepOperationId is required.");

        if (request.ErrorType is { Length: > ErrorEntry.MaxErrorTypeLength })
            return Refuse($"errorType is longer than {ErrorEntry.MaxErrorTypeLength} characters.");

        if (request.MessageContains is { Length: 0 or > ResumeFailedWorkflowsRequest.MaxMessageContainsLength })
            return Refuse(
                $"messageContains must be 1 to {ResumeFailedWorkflowsRequest.MaxMessageContainsLength} characters."
            );

        if (
            request.NormalizedMessage is { } normalizedMessage
            && IsLongerThan(normalizedMessage, ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength)
        )
            return Refuse(
                $"normalizedMessage is longer than {ResumeFailedWorkflowsRequest.MaxNormalizedMessageLength} characters."
            );

        if (request.FailedBefore is not { } failedBefore)
            return Refuse("failedBefore is required.");

        if (failedBefore > now)
            return Refuse(
                $"failedBefore ({failedBefore:O}) is after the engine's clock ({now:O}). It must not be in the future."
            );

        if (request.FailedFrom >= failedBefore)
            return Refuse("failedFrom must be before failedBefore.");

        if (request.Limit is not { } limit || limit < 1 || limit > ResumeFailedWorkflowsRequest.MaxLimit)
            return Refuse($"limit is required and must be from 1 to {ResumeFailedWorkflowsRequest.MaxLimit}.");

        if (request.PerMinute is < 1)
            return Refuse("perMinute must be at least 1.");

        if (request.ReleaseAfter is { } releaseAfter)
        {
            if (request.PerMinute is null)
                return Refuse("releaseAfter needs perMinute.");

            if (releaseAfter > now + ResumeFailedWorkflowsRequest.MaxReleaseDelay)
                return Refuse(
                    $"releaseAfter is more than {ResumeFailedWorkflowsRequest.MaxReleaseDelay.TotalHours:0} hours ahead."
                );
        }

        return (
            new WorkflowFailureSelection(
                request.StepOperationId,
                request.StepLabels ?? [],
                request.HttpStatusCode,
                request.ErrorType,
                request.MessageContains,
                request.NormalizedMessage,
                request.FailedFrom,
                failedBefore
            ),
            limit,
            null
        );
    }

    /// <inheritdoc/>
    public async Task<AbandonWorkflowResult> AbandonWorkflow(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        var now = timeProvider.GetUtcNow();
        var abandoned = await repository.AbandonWorkflow(workflowId, ns, now, cancellationToken);

        if (abandoned)
        {
            Metrics.WorkflowsAbandoned.Add(1);
            return new AbandonWorkflowResult.Abandoned(workflowId, now);
        }

        var info = await repository.GetWorkflowStatusInfo(workflowId, ns, cancellationToken);
        if (info is null)
            return new AbandonWorkflowResult.NotFound();

        // Idempotent replay: the write-off already exists, report success rather than conflict.
        // The abandon CAS stamped UpdatedAt with the abandonment time, so the replay reports the
        // original timestamp instead of the replay time.
        if (info.Status == PersistentItemStatus.Abandoned)
            return new AbandonWorkflowResult.AlreadyAbandoned(workflowId, info.UpdatedAt ?? now);

        return new AbandonWorkflowResult.NotAbandonable(info.Status);
    }

    /// <inheritdoc/>
    public async Task<NudgeWorkflowResult> NudgeWorkflow(
        Guid workflowId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        var now = timeProvider.GetUtcNow();
        var cleared = await repository.ClearBackoff(workflowId, ns, cancellationToken);

        if (cleared)
        {
            Metrics.WorkflowsNudged.Add(1);

            // Without the signal the nudge would only take effect on the processor's next poll tick,
            // which defeats the point of asking for an immediate re-check.
            workflowSignal.Signal();

            return new NudgeWorkflowResult.Nudged(workflowId, now);
        }

        var status = await repository.GetWorkflowStatus(workflowId, ns, cancellationToken);
        if (status is null)
            return new NudgeWorkflowResult.NotFound();

        // Parked but nothing to clear: the workflow is already due, so the nudge is a no-op success.
        if (status is PersistentItemStatus.Requeued or PersistentItemStatus.Waiting)
            return new NudgeWorkflowResult.AlreadyRunnable(workflowId);

        return new NudgeWorkflowResult.NotParked(status.Value);
    }

    /// <inheritdoc/>
    public async Task<FailWorkflowResult> FailWorkflow(
        Guid workflowId,
        string ns,
        string reason,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(reason))
            return new FailWorkflowResult.Invalid("Reason cannot be empty or whitespace.");

        if (reason.Length > FailWorkflowRequest.MaxReasonLength)
            return new FailWorkflowResult.Invalid(
                $"Reason is {reason.Length} characters, maximum is {FailWorkflowRequest.MaxReasonLength}."
            );

        var now = timeProvider.GetUtcNow();
        var failed = await repository.FailWorkflow(workflowId, ns, now, reason, cancellationToken);

        if (failed is not null)
        {
            Metrics.StepsFailed.Add(1, (TelemetryAttributes.Reason, "manual"), (TelemetryAttributes.Namespace, ns));
            Metrics.WorkflowsFailed.Add(
                1,
                (TelemetryAttributes.Reason, "manual"),
                (TelemetryAttributes.WorkflowIsHead, WorkflowExtensions.IsHeadTagValue(failed.IsHead)),
                (TelemetryAttributes.Namespace, ns)
            );

            // The failure may unblock dependents (they settle as DependencyFailed on their next
            // evaluation); signal so that happens on the next fetch cycle rather than the next poll tick.
            workflowSignal.Signal();

            return new FailWorkflowResult.Failed(workflowId, now);
        }

        var status = await repository.GetWorkflowStatus(workflowId, ns, cancellationToken);
        if (status is null)
            return new FailWorkflowResult.NotFound();

        return new FailWorkflowResult.NotParked(status.Value);
    }

    /// <summary><c>idempotency_key</c> and <c>collection_key</c> are both <c>varchar(200)</c>.</summary>
    private const int MaxMailboxKeyLength = 200;

    /// <summary>
    /// Length must be caught before the database: Postgres answers an over-long <c>varchar(200)</c> with SQLSTATE
    /// 22001, which the retry classifier reads as transient — a typo retried to the command timeout and logged as
    /// a suspected outage.
    /// </summary>
    private MailboxMintResult.Invalid? ValidateMailboxRequest(MailboxCreateRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return new MailboxMintResult.Invalid("IdempotencyKey cannot be empty or whitespace.");

        if (request.IdempotencyKey.Length > MaxMailboxKeyLength)
            return new MailboxMintResult.Invalid(
                $"IdempotencyKey '{request.IdempotencyKey[..50]}...' is {request.IdempotencyKey.Length} characters, maximum is {MaxMailboxKeyLength}."
            );

        if (request.CollectionKey is not null)
        {
            if (string.IsNullOrWhiteSpace(request.CollectionKey))
                return new MailboxMintResult.Invalid("CollectionKey cannot be empty or whitespace.");

            if (request.CollectionKey.Length > MaxMailboxKeyLength)
                return new MailboxMintResult.Invalid(
                    $"CollectionKey '{request.CollectionKey[..50]}...' is {request.CollectionKey.Length} characters, maximum is {MaxMailboxKeyLength}."
                );
        }

        if (request.Timeout <= TimeSpan.Zero)
            return new MailboxMintResult.Invalid($"Timeout must be greater than zero, but was {request.Timeout}.");

        if (request.Timeout > _settings.MaxMailboxTimeout)
            return new MailboxMintResult.Invalid(
                $"Timeout {request.Timeout} exceeds the maximum mailbox timeout of {_settings.MaxMailboxTimeout}."
            );

        return null;
    }

    /// <inheritdoc/>
    public async Task<MailboxMintResult> MintMailbox(
        string ns,
        MailboxCreateRequest request,
        CancellationToken cancellationToken = default
    )
    {
        if (ValidateMailboxRequest(request) is { } invalid)
            return invalid;

        var now = timeProvider.GetUtcNow();

        // Time-ordered so a mailbox id sorts by mint time, as every other engine-generated id does.
        var mailboxId = Guid.CreateVersion7(now);

        var result = await mintBuffer.Enqueue(
            mailboxId,
            ns,
            request.IdempotencyKey,
            request.CollectionKey,
            request.Timeout,
            now,
            cancellationToken
        );

        if (result is MailboxMintResult.Minted)
            Metrics.MailboxesCreated.Add(1);

        return result;
    }

    /// <inheritdoc/>
    public async Task<MailboxCloseResult> CloseMailbox(
        Guid mailboxId,
        string ns,
        CancellationToken cancellationToken = default
    )
    {
        // The closure metrics are the routine's, published by the repository after commit — the deadline sweep
        // runs the same routine without passing through here.
        return await closeBuffer.Enqueue(
            mailboxId,
            ns,
            MailboxDisposedReason.Request,
            timeProvider.GetUtcNow(),
            cancellationToken
        );
    }

    /// <summary>
    /// Key length for the reason <see cref="ValidateMailboxRequest"/> gives; the payload cap because it needs no
    /// row state, so refusing early spends no connection on an answer knowable from the request.
    /// </summary>
    private MailboxDeliveryResult? ValidateMailboxDeliveryRequest(MailboxDeliveryRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return new MailboxDeliveryResult.Invalid("IdempotencyKey cannot be empty or whitespace.");

        if (request.IdempotencyKey.Length > MaxMailboxKeyLength)
            return new MailboxDeliveryResult.Invalid(
                $"IdempotencyKey '{request.IdempotencyKey[..50]}...' is {request.IdempotencyKey.Length} characters, maximum is {MaxMailboxKeyLength}."
            );

        // Not redundant with the property being declared required: `required` makes the property appear in the
        // JSON, not be non-null in it, and an explicit null binds straight through.
        if (request.Payload is null)
            return new MailboxDeliveryResult.Invalid("Payload is required.");

        var payloadSize = Encoding.UTF8.GetByteCount(request.Payload);
        if (payloadSize > _settings.MaxMailboxPayloadSize)
            return new MailboxDeliveryResult.PayloadTooLarge(
                $"The delivery's payload is {payloadSize} bytes, maximum is {_settings.MaxMailboxPayloadSize}. "
                    + "Store large content externally and let the delivery carry a reference."
            );

        return null;
    }

    /// <inheritdoc/>
    public async Task<MailboxDeliveryResult> DeliverToMailbox(
        Guid mailboxId,
        string ns,
        MailboxDeliveryRequest request,
        CancellationToken cancellationToken = default
    )
    {
        var result =
            ValidateMailboxDeliveryRequest(request)
            ?? await deliveryBuffer.Enqueue(
                mailboxId,
                ns,
                request.IdempotencyKey,
                request.Payload,
                timeProvider.GetUtcNow(),
                cancellationToken
            );

        // Counted for every outcome, pre-lock refusals included, so a storm of bad forwards is visible in the
        // mailbox metrics and not only in HTTP status codes.
        Metrics.MailboxDeliveriesReceived.Add(
            1,
            (TelemetryAttributes.MailboxDeliveryOutcome, MailboxDeliveryOutcomeTag(result))
        );

        return result;
    }

    /// <summary>
    /// Internal so <c>MailboxDeliveryOutcomeTagTests</c> covers every case — the rarer ones cost a filled log
    /// or a malformed request to reach through the endpoint.
    /// </summary>
    internal static string MailboxDeliveryOutcomeTag(MailboxDeliveryResult result) =>
        result switch
        {
            MailboxDeliveryResult.Accepted => "accepted",
            MailboxDeliveryResult.Duplicate => "duplicate",
            MailboxDeliveryResult.NotFound => "not_found",
            MailboxDeliveryResult.Closed => "closed",
            MailboxDeliveryResult.LogFull => "log_full",
            MailboxDeliveryResult.PayloadTooLarge => "too_large",
            MailboxDeliveryResult.Invalid => "invalid",
            _ => throw new UnreachableException(),
        };

    /// <summary>
    /// Validates that all command types in the request are known to the registry
    /// and that command-specific validation passes (including typed deserialization).
    /// </summary>
    private CommandValidationResult ValidateCommands(WorkflowEnqueueRequest request)
    {
        for (int workflowIndex = 0; workflowIndex < request.Workflows.Count; workflowIndex++)
        {
            var workflow = request.Workflows[workflowIndex];
            for (int stepIndex = 0; stepIndex < workflow.Steps.Count; stepIndex++)
            {
                var step = workflow.Steps[stepIndex];
                var commandType = step.Command.Type;

                if (!registry.HasCommand(commandType))
                {
                    return new CommandValidationResult.Invalid(
                        $"Unknown command type '{commandType}' in workflow '{workflow.Ref ?? $"#{workflowIndex}"}' "
                            + $"step #{stepIndex}."
                    );
                }

                var command = registry.GetCommand(commandType);

                // Deserialize command data and workflow context using command's declared types
                object? typedCommandData = null;
                if (command.CommandDataType is not null)
                {
                    if (step.Command.Data is not { } rawData)
                    {
                        return new CommandValidationResult.Invalid(
                            $"Command '{commandType}' in workflow '{workflow.Ref ?? $"#{workflowIndex}"}' "
                                + $"step #{stepIndex} requires command data of type {command.CommandDataType.Name}, but none was provided"
                        );
                    }

                    try
                    {
                        typedCommandData = rawData.Deserialize(
                            command.CommandDataType,
                            CommandDefinition.SerializerOptions
                        );
                    }
                    catch (JsonException ex)
                    {
                        return new CommandValidationResult.Invalid(
                            $"Failed to deserialize command data for '{commandType}' in workflow "
                                + $"'{workflow.Ref ?? $"#{workflowIndex}"}' step #{stepIndex}: {ex.Message}"
                        );
                    }
                }

                object? typedWorkflowContext = null;
                if (command.WorkflowContextType is not null)
                {
                    if (request.Context is not { } rawContext)
                    {
                        return new CommandValidationResult.Invalid(
                            $"Command '{commandType}' in workflow '{workflow.Ref ?? $"#{workflowIndex}"}' "
                                + $"step #{stepIndex} requires workflow context of type {command.WorkflowContextType.Name}, but none was provided"
                        );
                    }

                    try
                    {
                        typedWorkflowContext = rawContext.Deserialize(
                            command.WorkflowContextType,
                            CommandDefinition.SerializerOptions
                        );
                    }
                    catch (JsonException ex)
                    {
                        return new CommandValidationResult.Invalid(
                            $"Failed to deserialize workflow context for '{commandType}' in workflow "
                                + $"'{workflow.Ref ?? $"#{workflowIndex}"}' step #{stepIndex}: {ex.Message}"
                        );
                    }
                }

                var validationResult = command.Validate(typedCommandData, typedWorkflowContext);
                if (validationResult is CommandValidationResult.Invalid error)
                {
                    return new CommandValidationResult.Invalid(
                        $"Validation failed for '{commandType}' command in workflow '{workflow.Ref ?? $"#{workflowIndex}"}' "
                            + $"step #{stepIndex}: {error.Message}"
                    );
                }
            }
        }

        return new CommandValidationResult.Valid();
    }

    /// <summary>
    /// Validates request-level constraints before more expensive graph and command validation.
    /// </summary>
    private RequestConstraintValidationResult ValidateRequestConstraints(
        WorkflowEnqueueRequest request,
        WorkflowRequestMetadata metadata
    )
    {
        if (request.Workflows.Count > _settings.MaxWorkflowsPerRequest)
            return new RequestConstraintValidationResult.Invalid(
                $"Request contains {request.Workflows.Count} workflows, maximum is {_settings.MaxWorkflowsPerRequest}."
            );

        if (request.Labels is not null && request.Labels.Count > _settings.MaxLabels)
            return new RequestConstraintValidationResult.Invalid(
                $"Request contains {request.Labels.Count} labels, maximum is {_settings.MaxLabels}."
            );

        // Validate collection key extracted from headers/query params when present.
        if (metadata.CollectionKey is not null)
        {
            if (string.IsNullOrWhiteSpace(metadata.CollectionKey))
                return new RequestConstraintValidationResult.Invalid("CollectionKey cannot be empty or whitespace.");

            if (metadata.CollectionKey.Length > 200)
                return new RequestConstraintValidationResult.Invalid(
                    $"CollectionKey '{metadata.CollectionKey[..50]}...' is {metadata.CollectionKey.Length} characters, maximum is 200."
                );
        }

        for (int i = 0; i < request.Workflows.Count; i++)
        {
            var workflow = request.Workflows[i];
            if (workflow.Steps.Count > _settings.MaxStepsPerWorkflow)
                return new RequestConstraintValidationResult.Invalid(
                    $"Workflow '{workflow.Ref ?? $"#{i}"}' contains {workflow.Steps.Count} steps, maximum is {_settings.MaxStepsPerWorkflow}."
                );

            // "At most one mailbox block" and "the delivery lands in the first step" need no check — both are
            // the shape of the type. The rest is checkable.
            if (workflow.Mailbox is { } mailbox)
            {
                if (mailbox.Id == Guid.Empty)
                    return new RequestConstraintValidationResult.Invalid(
                        $"Workflow '{workflow.Ref ?? $"#{i}"}' declares a mailbox with an empty id."
                    );

                // A held row has no schedule — nothing consults its StartAt — so honoring both would mean
                // silently ignoring one.
                if (workflow.StartAt is { } startAt)
                    return new RequestConstraintValidationResult.Invalid(
                        $"Workflow '{workflow.Ref ?? $"#{i}"}' declares both a mailbox and a startAt ({startAt:O}); a mailbox receiver has no schedule."
                    );

                if (workflow.Steps.Count == 0)
                    return new RequestConstraintValidationResult.Invalid(
                        $"Workflow '{workflow.Ref ?? $"#{i}"}' declares a mailbox but has no steps to receive into."
                    );
            }

            for (int j = 0; j < workflow.Steps.Count; j++)
            {
                var step = workflow.Steps[j];
                if (step.Labels is not null && step.Labels.Count > _settings.MaxLabels)
                    return new RequestConstraintValidationResult.Invalid(
                        $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' contains {step.Labels.Count} labels, maximum is {_settings.MaxLabels}."
                    );

                if (step.Command.MaxExecutionTime is { } maxExecutionTime)
                {
                    if (maxExecutionTime <= TimeSpan.Zero)
                        return new RequestConstraintValidationResult.Invalid(
                            $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' has a non-positive maxExecutionTime ({maxExecutionTime})."
                        );

                    if (maxExecutionTime > _settings.MaxStepCommandTimeout)
                        return new RequestConstraintValidationResult.Invalid(
                            $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' has maxExecutionTime {maxExecutionTime}, maximum is {_settings.MaxStepCommandTimeout}."
                        );
                }

                if (step.Command.WaitBudget is { } waitBudget)
                {
                    if (waitBudget <= TimeSpan.Zero)
                        return new RequestConstraintValidationResult.Invalid(
                            $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' has a non-positive waitBudget ({waitBudget})."
                        );

                    if (waitBudget > _settings.MaxStepWaitBudget)
                        return new RequestConstraintValidationResult.Invalid(
                            $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' has waitBudget {waitBudget}, maximum is {_settings.MaxStepWaitBudget}."
                        );
                }

                if (step.RetryStrategy is { } retryStrategy && ValidateStepRetryStrategy(retryStrategy) is { } error)
                    return new RequestConstraintValidationResult.Invalid(
                        $"Step '{step.OperationId}' in workflow '{workflow.Ref ?? $"#{i}"}' {error}"
                    );
            }
        }

        return new RequestConstraintValidationResult.Valid();
    }

    /// <summary>
    /// Validates a client-supplied step retry strategy, returning an error fragment or null when valid.
    /// A client strategy replaces the engine default wholesale, so degenerate values (negative fields,
    /// zero-delay retries) must be rejected here — nothing downstream bounds them.
    /// </summary>
    private static string? ValidateStepRetryStrategy(RetryStrategy retryStrategy)
    {
        if (!Enum.IsDefined(retryStrategy.BackoffType))
            return $"has an unknown retryStrategy.backoffType ({retryStrategy.BackoffType}).";

        if (retryStrategy.BaseInterval < TimeSpan.Zero)
            return $"has a negative retryStrategy.baseInterval ({retryStrategy.BaseInterval}).";

        if (retryStrategy.MaxRetries is < 0)
            return $"has a negative retryStrategy.maxRetries ({retryStrategy.MaxRetries}).";

        if (retryStrategy.BaseInterval == TimeSpan.Zero && retryStrategy.MaxRetries != 0)
            return "has a retryStrategy with a zero baseInterval while retries are enabled, which would retry in a tight loop.";

        if (retryStrategy.MaxDelay is { } maxDelay && maxDelay < TimeSpan.Zero)
            return $"has a negative retryStrategy.maxDelay ({maxDelay}).";

        if (retryStrategy.MaxDuration is { } maxDuration && maxDuration <= TimeSpan.Zero)
            return $"has a non-positive retryStrategy.maxDuration ({maxDuration}).";

        return null;
    }
}
