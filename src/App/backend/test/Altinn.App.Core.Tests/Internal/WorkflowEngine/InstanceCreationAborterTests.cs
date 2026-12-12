using System.Net;
using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class InstanceCreationAborterTests
{
    private const string Org = "ttd";
    private const string App = "test-app";
    private const string Namespace = $"{Org}/{App}";
    private const int InstanceOwnerPartyId = 1337;

    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _instanceGuid = Guid.NewGuid();
    private readonly Mock<IWorkflowEngineClient> _engine = new(MockBehavior.Strict);
    private readonly Mock<IInstanceClientWithStorageMetadata> _instanceClient = new(MockBehavior.Strict);
    private readonly Mock<IInstanceMutationClient> _mutationClient = new(MockBehavior.Strict);
    private static readonly StorageVersionMetadata _versionsAtEnqueue = new(InstanceVersion: 2, ProcessStateVersion: 1);

    private IReadOnlyList<StepStatusResponse> _workflowSteps =
    [
        CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
    ];
    private readonly List<(
        StorageInstanceMutationRequest Mutation,
        StorageWritePreconditions? Preconditions,
        StorageAuthenticationMethod? Authentication
    )> _deletes = [];
    private readonly List<(
        StorageInstanceMutationRequest Mutation,
        StorageWritePreconditions? Preconditions,
        StorageAuthenticationMethod? Authentication
    )> _releases = [];
    private readonly Mock<IAuthorizationService> _authorization = new(MockBehavior.Strict);
    private bool _callerMayDelete = true;
    private bool _callerMayWrite = true;
    private Instance? _stored;
    private StorageVersionMetadata _storedVersions = StorageVersionMetadata.Empty;

    [Fact]
    public async Task Abort_FailedWorkflow_DeletesTheInstanceThenAbandonsTheWorkflow()
    {
        var calls = new List<string>();
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(() => calls.Add("delete"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(["delete", "abandon"], calls);
        var release = Assert.Single(_releases);
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), release.Authentication);
        Assert.Equal(ProcessStatus.Processing, release.Mutation.ExpectedProcessStatus);
        Assert.Equal(ProcessStatus.Idle, release.Mutation.ProcessState?.State?.Status);
        Assert.Equal("StartEvent_1", release.Mutation.ProcessState?.State?.StartEvent);
        Assert.Null(release.Mutation.DeleteInstance);
        Assert.Equal(7, release.Preconditions?.InstanceVersion);
        Assert.Equal(3, release.Preconditions?.ProcessStateVersion);
        Assert.True(Guid.TryParse(release.Preconditions?.IdempotencyKey, out _));
        var delete = Assert.Single(_deletes);
        Assert.Null(delete.Authentication);
        Assert.True(delete.Mutation.DeleteInstance?.Hard);
        Assert.Equal(ProcessStatus.Idle, delete.Mutation.ExpectedProcessStatus);
        Assert.Null(delete.Mutation.ProcessState);
        Assert.Equal(8, delete.Preconditions?.InstanceVersion);
        Assert.Equal(4, delete.Preconditions?.ProcessStateVersion);
        Assert.True(Guid.TryParse(delete.Preconditions?.IdempotencyKey, out _));
        _engine.Verify(
            c => c.CancelWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Abort_RunningWorkflow_CancelsItAndWaitsForItToStopBeforeDeleting()
    {
        var calls = new List<string>();
        SetupWorkflowStatuses(
            PersistentItemStatus.Processing,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Canceled
        );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("cancel"))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(() => calls.Add("delete"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(["cancel", "delete", "abandon"], calls);
    }

    [Fact]
    public async Task Abort_WorkflowCompletesBeforeTheCancelLands_ReturnsTheCreatedInstance()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Processing, PersistentItemStatus.Completed);
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("already terminal", null, HttpStatusCode.Conflict));
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_CancellationHasNotLandedInTime_DeletesTheInstanceAnyway()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Enqueued);
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("still active", null, HttpStatusCode.Conflict));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(7, Assert.Single(_releases).Preconditions?.InstanceVersion);
        Assert.Equal(8, Assert.Single(_deletes).Preconditions?.InstanceVersion);
    }

    [Fact]
    public async Task Abort_WorkflowCompletesWhileItsCancellationIsPending_ReturnsTheCreatedInstance()
    {
        SetupWorkflowStatuses(
            PersistentItemStatus.Processing,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Completed
        );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4));
        InstanceCreationAborter aborter = CreateAborter();
        aborter.WorkflowStopTimeoutMs = 200;

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_CancelLandsAfterTheWorkflowReleasedTheInstance_KeepsTheInstanceAndResumesTheWorkflow()
    {
        _workflowSteps =
        [
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed),
            CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Canceled),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.Processing, PersistentItemStatus.Canceled);
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        _engine
            .Setup(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, []));
        Instance stored = SetupStoredInstance(
            new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4),
            ProcessStatus.Idle
        );

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
        _engine.Verify(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Abort_WorkflowFailedAfterItReleasedTheInstance_KeepsTheInstanceAndReportsTheWorkflowAsStopped()
    {
        _workflowSteps =
        [
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed),
            CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Failed),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(
            new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4),
            ProcessStatus.Idle
        );

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.CreatedButStopped, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_ReleaseIsInStorageButTheEngineNeverGotTheAnswer_KeepsTheInstanceAndResumesTheWorkflow()
    {
        _workflowSteps =
        [
            CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
            CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Canceled),
            CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Enqueued),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.Canceled);
        _engine
            .Setup(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, []));
        Instance stored = SetupStoredInstance(
            new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4),
            ProcessStatus.Idle
        );
        SetupStorageWrites();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
        _engine.Verify(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Abort_InstanceIsHeldButThisWorkflowNeverClaimedIt_KeepsTheInstance()
    {
        _workflowSteps =
        [
            CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Enqueued),
            CreateStep(CommitProcessState.Key, PersistentItemStatus.Enqueued),
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Enqueued),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.DependencyFailed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4));
        SetupStorageWrites();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, result.Outcome);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_UnclaimedInstanceHasChangedSinceTheWorkflowWasEnqueued_KeepsTheInstance()
    {
        _workflowSteps = [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Failed)];
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 1), ProcessStatus.Idle);
        SetupStorageWrites();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.ChangedByOthers, result.Outcome);
        Assert.Empty(_deletes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_CancelIsPendingAfterTheWorkflowReleasedTheInstance_ResumesTheWorkflowOnlyWhenItHasStopped(
        bool cancelLands
    )
    {
        StepStatusResponse[] released =
        [
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed),
            CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Enqueued),
        ];
        WorkflowStatusResponse stopping = CreateWorkflow(
            PersistentItemStatus.Processing,
            released,
            cancellationRequested: true
        );
        SetupWorkflowReads(
            CreateWorkflow(
                PersistentItemStatus.Processing,
                [CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Processing)]
            ),
            stopping,
            stopping,
            stopping,
            cancelLands
                ? CreateWorkflow(
                    PersistentItemStatus.Canceled,
                    [released[0], CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Canceled)],
                    cancellationRequested: true
                )
                : stopping
        );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        _engine
            .Setup(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, []));
        Instance stored = SetupStoredInstance(
            new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4),
            ProcessStatus.Idle
        );
        InstanceCreationAborter aborter = CreateAborter();
        aborter.WorkflowStopTimeoutMs = 200;

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(
            cancelLands ? InstanceCreationAbortOutcome.Created : InstanceCreationAbortOutcome.CreatedButStopped,
            result.Outcome
        );
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
        _engine.Verify(
            c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()),
            cancelLands ? Times.Once : Times.Never
        );
    }

    [Theory]
    [InlineData(true, HttpStatusCode.Conflict)]
    [InlineData(false, HttpStatusCode.Conflict)]
    [InlineData(true, null)]
    [InlineData(false, null)]
    public async Task Abort_ResumeIsRefusedOrNotAnswered_GoesByWhatTheWorkflowIsNow(
        bool completed,
        HttpStatusCode? resumeStatus
    )
    {
        StepStatusResponse released = CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed);
        WorkflowStatusResponse latest = CreateWorkflow(
            PersistentItemStatus.Canceled,
            [released, CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Canceled)],
            cancellationRequested: true
        );
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => latest);
        _engine
            .Setup(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                latest = completed
                    ? CreateWorkflow(
                        PersistentItemStatus.Completed,
                        [released, CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Completed)]
                    )
                    : CreateWorkflow(
                        PersistentItemStatus.Failed,
                        [released, CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Failed)]
                    );
                return Task.FromException<ResumeWorkflowResponse>(
                    new HttpRequestException("no resume answer", null, resumeStatus)
                );
            });
        Instance stored = SetupStoredInstance(
            new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4),
            ProcessStatus.Idle
        );

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(
            completed ? InstanceCreationAbortOutcome.Created : InstanceCreationAbortOutcome.CreatedButStopped,
            result.Outcome
        );
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_EngineIsSlowToAnswerAReadAfterTheCancel_StopsWaitingWhenTheTimeIsUp()
    {
        int reads = 0;
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Returns(() =>
                ++reads == 2
                    ? new TaskCompletionSource<WorkflowStatusResponse?>().Task
                    : Task.FromResult<WorkflowStatusResponse?>(
                        CreateWorkflow(
                            PersistentItemStatus.Processing,
                            _workflowSteps,
                            cancellationRequested: reads > 1
                        )
                    )
            );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("still active", null, HttpStatusCode.Conflict));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(3, reads);
    }

    [Fact]
    public async Task Abort_EngineDoesNotAnswerAReadAfterTheCancel_ReadsAgainAndDeletesTheInstance()
    {
        int reads = 0;
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
                ++reads switch
                {
                    1 => CreateWorkflow(PersistentItemStatus.Processing, _workflowSteps),
                    2 => throw new HttpRequestException("bad gateway", null, HttpStatusCode.BadGateway),
                    _ => CreateWorkflow(PersistentItemStatus.Canceled, _workflowSteps, cancellationRequested: true),
                }
            );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Single(_deletes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_WorkflowAnnouncesBeforeItReleases_DeletesTheInstanceOnlyWhileItIsUnclaimed(bool claimed)
    {
        _workflowSteps =
        [
            CreateStep(
                ProcessingStatusAcquirer.Key,
                claimed ? PersistentItemStatus.Completed : PersistentItemStatus.Canceled
            ),
            CreateStep(
                CommitProcessState.Key,
                claimed ? PersistentItemStatus.Completed : PersistentItemStatus.Enqueued
            ),
            CreateStep($"{StartTask.Key}: 0", claimed ? PersistentItemStatus.Canceled : PersistentItemStatus.Enqueued),
            CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Enqueued),
            CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Enqueued),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.Processing, PersistentItemStatus.Canceled);
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        if (claimed)
        {
            SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        }
        else
        {
            SetupStoredInstance(_versionsAtEnqueue, ProcessStatus.Idle);
        }
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(
            claimed ? InstanceCreationAbortOutcome.NotDeleted : InstanceCreationAbortOutcome.Deleted,
            result.Outcome
        );
        Assert.Equal(claimed ? 0 : 1, _deletes.Count);
    }

    [Fact]
    public async Task Abort_EngineDoesNotKnowTheWorkflow_LeavesTheInstanceAlone()
    {
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowStatusResponse?)null);

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotStopped, result.Outcome);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_EngineDoesNotAnswer_LeavesTheInstanceAlone()
    {
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("engine is down"));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotStopped, result.Outcome);
        Assert.Empty(_deletes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Abort_EngineDoesNotAnswerTheCancel_GoesByWhetherTheNextReadShowsItAccepted(
        bool accepted,
        bool answerCannotBeRead
    )
    {
        SetupWorkflowReads(
            CreateWorkflow(PersistentItemStatus.Processing, _workflowSteps),
            CreateWorkflow(PersistentItemStatus.Processing, _workflowSteps, cancellationRequested: accepted),
            CreateWorkflow(
                accepted ? PersistentItemStatus.Canceled : PersistentItemStatus.Processing,
                _workflowSteps,
                cancellationRequested: accepted
            )
        );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                answerCannotBeRead
                    ? new System.Text.Json.JsonException("the answer to the cancel is not a cancel response")
                    : new HttpRequestException("the answer to the cancel was lost")
            );
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(
            accepted ? InstanceCreationAbortOutcome.Deleted : InstanceCreationAbortOutcome.NotStopped,
            result.Outcome
        );
        Assert.Equal(accepted ? 1 : 0, _deletes.Count);
    }

    [Fact]
    public async Task Abort_LateWriteMovesTheVersionsBeforeTheRelease_ReleasesFromAFreshRead()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            releaseFailures: [new PlatformHttpException(HttpStatusCode.PreconditionFailed, "version mismatch")]
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                new InstanceWithStorageMetadata(
                    stored,
                    new StorageVersionMetadata(InstanceVersion: _releases.Count == 0 ? 7 : 8, ProcessStateVersion: 3)
                )
            );

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(2, _releases.Count);
        Assert.Equal(8, _releases[1].Preconditions?.InstanceVersion);
        Assert.Equal(3, _releases[1].Preconditions?.ProcessStateVersion);
        var delete = Assert.Single(_deletes);
        Assert.Equal(9, delete.Preconditions?.InstanceVersion);
        Assert.Equal(4, delete.Preconditions?.ProcessStateVersion);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Abort_CallerLacksARightTheDeleteNeeds_KeepsTheInstanceHeldAndTheWorkflowAsFailed(
        bool mayWrite,
        bool mayDelete
    )
    {
        _callerMayWrite = mayWrite;
        _callerMayDelete = mayDelete;
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, result.Outcome);
        Assert.Empty(_releases);
        Assert.Empty(_deletes);
        Assert.Equal(ProcessStatus.Processing, stored.Process.Status);
        _engine.Verify(
            c => c.AbandonWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Abort_StorageRefusesTheDeleteAfterTheRelease_ReportsTheInstanceAsReleasedAndAbandonsTheWorkflow()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(failFirstWith: new PlatformHttpException(HttpStatusCode.Forbidden, "forbidden"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, result.Outcome);
        Assert.Single(_releases);
        Assert.Single(_deletes);
        _engine.Verify(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Abort_SomeoneWritesBetweenTheReleaseAndTheDelete_LeavesTheInstanceAsItIs()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            failFirstWith: new PlatformHttpException(HttpStatusCode.PreconditionFailed, "version mismatch")
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                new InstanceWithStorageMetadata(
                    stored,
                    _releases.Count == 0 ? _storedVersions : new StorageVersionMetadata(9, 4)
                )
            );

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, result.Outcome);
        Assert.Single(_deletes);
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task Abort_ReleaseWasAppliedUnansweredAndStorageRefusesItWhenSentAgain_LeavesTheInstanceAndTheWorkflowAsTheyAre(
        HttpStatusCode refusal
    )
    {
        _workflowSteps =
        [
            CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
            CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
            CreateStep(OnTaskStartingHook.Key, PersistentItemStatus.Canceled),
            CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Enqueued),
        ];
        SetupWorkflowStatuses(PersistentItemStatus.Canceled);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            releaseFailures:
            [
                new HttpRequestException("the answer to the release was lost"),
                new PlatformHttpException(refusal, "refused"),
            ]
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                if (_releases.Count == 0)
                {
                    return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(7, 3));
                }

                stored.Process.Status = ProcessStatus.Idle;
                return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(9, 4));
            });

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, result.Outcome);
        Assert.Equal(2, _releases.Count);
        Assert.Empty(_deletes);
        _engine.Verify(
            c =>
                c.ResumeWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
        _engine.Verify(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Abort_WorkflowReleasedTheInstanceItselfBeforeTheReleaseWasSentAgain_KeepsTheCreatedInstance()
    {
        StepStatusResponse acquired = CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed);
        WorkflowStatusResponse releasing = CreateWorkflow(
            PersistentItemStatus.Canceled,
            [acquired, CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Processing)]
        );
        WorkflowStatusResponse released = CreateWorkflow(
            PersistentItemStatus.Canceled,
            [
                acquired,
                CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed),
                CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Canceled),
            ]
        );
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _releases.Count < 2 ? releasing : released);
        _engine
            .Setup(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, []));
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            releaseFailures:
            [
                new HttpRequestException("the release never reached Storage"),
                new PlatformHttpException(HttpStatusCode.PreconditionFailed, "version mismatch"),
            ]
        );
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                if (_releases.Count == 0)
                {
                    return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(7, 3));
                }

                stored.Process.Status = ProcessStatus.Idle;
                return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(8, 4));
            });

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_deletes);
        _engine.Verify(c => c.ResumeWorkflow(Namespace, _workflowId, false, It.IsAny<CancellationToken>()), Times.Once);
        _engine.Verify(
            c => c.AbandonWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Abort_InstanceCannotBeReadAfterAReleaseStorageNeverAnswered_LeavesTheWorkflowAndPointsToNoResume()
    {
        var noAnswer = new PlatformHttpException(HttpStatusCode.ServiceUnavailable, "no answer");
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(releaseFailures: [noAnswer, noAnswer, noAnswer]);
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                _releases.Count == 0
                    ? new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(7, 3))
                    : throw noAnswer
            );

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, result.Outcome);
        Assert.True(result.WorkflowKept);
        Assert.Empty(_deletes);
        _engine.Verify(
            c => c.AbandonWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Abort_StorageTookTheReleaseButItsAnswerCouldNotBeRead_ReportsTheInstanceAsReleased()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(releaseFailures: [new Newtonsoft.Json.JsonException("no instance in the answer")]);
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                if (_releases.Count == 0)
                {
                    return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(7, 3));
                }

                stored.Process.Status = ProcessStatus.Idle;
                return new InstanceWithStorageMetadata(stored, new StorageVersionMetadata(8, 4));
            });

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, result.Outcome);
        Assert.Single(_releases);
        Assert.Empty(_deletes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_StorageAnswersTheDeleteWithNotFound_ReportsWhatTheNextReadShows(bool instanceIsGone)
    {
        _workflowSteps = [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Failed)];
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(_versionsAtEnqueue, ProcessStatus.Idle);
        SetupStorageWrites(failAlwaysWith: new PlatformHttpException(HttpStatusCode.NotFound, "not found"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));
        InstanceCreationAborter aborter = CreateAborter();
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                _deletes.Count > 0 && instanceIsGone
                    ? throw new PlatformHttpException(HttpStatusCode.NotFound, "not found")
                    : new InstanceWithStorageMetadata(stored, _versionsAtEnqueue)
            );

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(
            instanceIsGone ? InstanceCreationAbortOutcome.Deleted : InstanceCreationAbortOutcome.NotDeleted,
            result.Outcome
        );
        Assert.Single(_deletes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_StorageNeverAnswersTheRelease_ReportsWhatTheNextReadShows(bool releaseWasApplied)
    {
        var noAnswer = new PlatformHttpException(HttpStatusCode.ServiceUnavailable, "no answer");
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(releaseFailures: [noAnswer, noAnswer, noAnswer]);
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));
        InstanceCreationAborter aborter = CreateAborter();
        int reads = 0;
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
            {
                if (++reads > 1 && releaseWasApplied)
                {
                    stored.Process.Status = ProcessStatus.Idle;
                }

                return new InstanceWithStorageMetadata(stored, _storedVersions);
            });

        InstanceCreationAbortResult result = await aborter.Abort(
            CreateInstance(),
            _versionsAtEnqueue,
            _workflowId,
            default
        );

        Assert.Equal(
            releaseWasApplied
                ? InstanceCreationAbortOutcome.ReleasedButNotDeleted
                : InstanceCreationAbortOutcome.NotDeleted,
            result.Outcome
        );
        Assert.Equal(3, _releases.Count);
        Assert.Single(_releases.Select(release => release.Preconditions?.IdempotencyKey).Distinct());
        Assert.Empty(_deletes);
        _engine.Verify(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Abort_InstanceWasNeverClaimed_DeletesItAsIdleAndAsTheCaller()
    {
        _workflowSteps = [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Failed)];
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 2, ProcessStateVersion: 1), ProcessStatus.Idle);
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        var delete = Assert.Single(_deletes);
        Assert.Equal(ProcessStatus.Idle, delete.Mutation.ExpectedProcessStatus);
        Assert.Null(delete.Authentication);
    }

    [Fact]
    public async Task Abort_AbandonFails_StillReportsTheInstanceAsDeleted()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("engine is down"));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
    }

    [Fact]
    public async Task Abort_StorageAppliedTheDeleteButDidNotAnswer_ReportsTheInstanceAsDeleted()
    {
        using var telemetry = new TelemetrySink();
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            failFirstWith: new PlatformHttpException(HttpStatusCode.BadGateway, "no answer"),
            deleteIsApplied: () => true
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        Instance instance = CreateInstance();
        instance.Created = DateTime.UtcNow.AddMinutes(-1);

        InstanceCreationAbortResult result = await CreateAborter(telemetry.Object)
            .Abort(instance, _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Single(_releases);
        Assert.Single(_deletes);
        Assert.Equal(1, DeletionsCounted(telemetry));
        Assert.Single(Measurements(telemetry, Telemetry.Instances.MetricNameInstancesDuration));
        _engine.Verify(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_CountsADeletionOnlyWhenItDeletedTheInstanceItself(bool alreadyDeleted)
    {
        using var telemetry = new TelemetrySink();
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        if (alreadyDeleted)
        {
            stored.Status = new InstanceStatus { IsHardDeleted = true };
        }

        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter(telemetry.Object)
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(alreadyDeleted ? 0 : 1, _deletes.Count);
        Assert.Equal(alreadyDeleted ? 0 : 1, DeletionsCounted(telemetry));
    }

    [Fact]
    public async Task Abort_StorageDidNotAnswerTheDelete_DeletesAgainAtTheReleasedVersions()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(failFirstWith: new HttpRequestException("connection reset"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Single(_releases);
        Assert.Equal([8, 8], _deletes.Select(delete => delete.Preconditions?.InstanceVersion));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_StorageNeverAnswersTheDelete_ReportsWhatTheLastReadShows(bool lastDeleteWasApplied)
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(
            failAlwaysWith: new PlatformHttpException(HttpStatusCode.ServiceUnavailable, "no answer"),
            deleteIsApplied: () => lastDeleteWasApplied && _deletes.Count == 3
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(
            lastDeleteWasApplied
                ? InstanceCreationAbortOutcome.Deleted
                : InstanceCreationAbortOutcome.ReleasedButNotDeleted,
            result.Outcome
        );
        Assert.Single(_releases);
        Assert.Equal(3, _deletes.Count);
    }

    [Fact]
    public async Task Abort_ResumedWorkflowCreatesTheInstanceWhileItIsStoppedForTheLastTime_ReturnsTheCreatedInstance()
    {
        StepStatusResponse acquired = CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed);
        WorkflowStatusResponse failed = CreateWorkflow(PersistentItemStatus.Failed, [acquired]);
        WorkflowStatusResponse resumed = CreateWorkflow(PersistentItemStatus.Processing, [acquired]);
        WorkflowStatusResponse completed = CreateWorkflow(
            PersistentItemStatus.Completed,
            [acquired, CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed)]
        );
        SetupWorkflowReads(failed, resumed, failed, resumed, failed, resumed, completed);
        Instance stored = SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Created, result.Outcome);
        Assert.Same(stored, result.CreatedInstance);
        Assert.Empty(_releases);
        Assert.Empty(_deletes);
    }

    [Fact]
    public async Task Abort_FailedWorkflowWasResumedBeforeTheDelete_StopsItAgainThenDeletes()
    {
        var calls = new List<string>();
        SetupWorkflowStatuses(
            PersistentItemStatus.Failed,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Processing,
            PersistentItemStatus.Canceled
        );
        _engine
            .Setup(c => c.CancelWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("cancel"))
            .ReturnsAsync(new CancelWorkflowResponse(_workflowId, DateTimeOffset.UtcNow, false));
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupStorageWrites(() => calls.Add("delete"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(["cancel", "delete", "abandon"], calls);
    }

    private static double DeletionsCounted(TelemetrySink telemetry) =>
        Measurements(telemetry, Telemetry.Instances.MetricNameInstancesDeleted).Sum(measurement => measurement.Value);

    private static IReadOnlyList<MetricMeasurement> Measurements(TelemetrySink telemetry, string metricName) =>
        [
            .. telemetry
                .CapturedMetrics.Where(metric => metric.Key.Name == metricName)
                .SelectMany(metric => metric.Value),
        ];

    private InstanceCreationAborter CreateAborter(Telemetry? telemetry = null) =>
        new(
            _engine.Object,
            _instanceClient.Object,
            _mutationClient.Object,
            SetupAuthorization(),
            new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = _caller } },
            new AppIdentifier(Org, App),
            NullLogger<InstanceCreationAborter>.Instance,
            new TimeSkippingTimeProvider(),
            telemetry
        )
        {
            WorkflowStopTimeoutMs = 1_000,
        };

    private static readonly ClaimsPrincipal _caller = new(new ClaimsIdentity("test"));

    private IAuthorizationService SetupAuthorization()
    {
        _authorization
            .Setup(a =>
                a.AuthorizeAction(
                    new AppIdentifier(Org, App),
                    It.IsAny<InstanceIdentifier>(),
                    _caller,
                    "delete",
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => _callerMayDelete);
        _authorization
            .Setup(a =>
                a.AuthorizeAction(
                    new AppIdentifier(Org, App),
                    It.IsAny<InstanceIdentifier>(),
                    _caller,
                    "write",
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => _callerMayWrite);
        return _authorization.Object;
    }

    /// <summary>
    /// The engine reports the workflow in each of <paramref name="statuses"/> in turn, and stays on the last.
    /// </summary>
    private void SetupWorkflowStatuses(params PersistentItemStatus[] statuses)
    {
        int reads = 0;
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => CreateWorkflow(statuses[Math.Min(reads++, statuses.Length - 1)], _workflowSteps));
    }

    /// <summary>
    /// The engine reports the workflow as each of <paramref name="reads"/> in turn, and stays on the last.
    /// </summary>
    private void SetupWorkflowReads(params WorkflowStatusResponse[] reads)
    {
        int read = 0;
        _engine
            .Setup(c => c.GetWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => reads[Math.Min(read++, reads.Length - 1)]);
    }

    private WorkflowStatusResponse CreateWorkflow(
        PersistentItemStatus status,
        IReadOnlyList<StepStatusResponse> steps,
        bool cancellationRequested = false
    ) =>
        new()
        {
            DatabaseId = _workflowId,
            OperationId = "Process next: StartEvent_1 -> Task_1",
            IdempotencyKey = "creation",
            Namespace = Namespace,
            CreatedAt = DateTimeOffset.UtcNow,
            CancellationRequestedAt = cancellationRequested ? DateTimeOffset.UtcNow : null,
            OverallStatus = status,
            Role = WorkflowRole.Primary,
            Steps = steps,
        };

    private static StepStatusResponse CreateStep(string operationId, PersistentItemStatus status) =>
        new()
        {
            OperationId = operationId,
            ProcessingOrder = 0,
            Command = new StepStatusResponse.CommandDetails { Type = "app" },
            Status = status,
            RetryCount = 0,
        };

    private Instance SetupStoredInstance(
        StorageVersionMetadata versions,
        ProcessStatus processStatus = ProcessStatus.Processing
    )
    {
        Instance stored = CreateInstance(processStatus);
        _stored = stored;
        _storedVersions = versions;
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() => new InstanceWithStorageMetadata(_stored, _storedVersions));
        return stored;
    }

    /// <summary>
    /// Storage takes a release and a delete. A release sets the stored instance to idle and raises both versions.
    /// </summary>
    /// <param name="onDelete">Runs when a delete is taken.</param>
    /// <param name="failFirstWith">What the first delete fails with.</param>
    /// <param name="failAlwaysWith">What every delete fails with.</param>
    /// <param name="deleteIsApplied">Whether a delete that fails is applied all the same.</param>
    /// <param name="releaseFailures">What each release in turn fails with, where null is a release that is taken.</param>
    private void SetupStorageWrites(
        Action? onDelete = null,
        Exception? failFirstWith = null,
        Exception? failAlwaysWith = null,
        Func<bool>? deleteIsApplied = null,
        Exception?[]? releaseFailures = null
    )
    {
        _mutationClient
            .Setup(c =>
                c.CommitInstanceMutationWithStorageMetadata(
                    InstanceOwnerPartyId,
                    _instanceGuid,
                    It.IsAny<StorageInstanceMutationRequest>(),
                    It.IsAny<IReadOnlyDictionary<string, StorageInstanceMutationContent>>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<StorageWritePreconditions?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Returns(
                (
                    int _,
                    Guid _,
                    StorageInstanceMutationRequest mutation,
                    IReadOnlyDictionary<string, StorageInstanceMutationContent> _,
                    StorageAuthenticationMethod? authentication,
                    StorageWritePreconditions? preconditions,
                    CancellationToken _
                ) =>
                {
                    if (mutation.DeleteInstance is null)
                    {
                        _releases.Add((mutation, preconditions, authentication));
                        if (releaseFailures?.ElementAtOrDefault(_releases.Count - 1) is { } releaseFailure)
                        {
                            throw releaseFailure;
                        }

                        var released = new StorageVersionMetadata(
                            preconditions?.InstanceVersion + 1,
                            preconditions?.ProcessStateVersion + 1
                        );
                        if (_stored is not null)
                        {
                            _stored.Process.Status = ProcessStatus.Idle;
                            _storedVersions = released;
                        }

                        return Task.FromResult(
                            new InstanceMutationWithStorageMetadata(_stored ?? CreateInstance(), released)
                        );
                    }

                    _deletes.Add((mutation, preconditions, authentication));
                    Exception? failure =
                        failFirstWith is not null && _deletes.Count == 1 ? failFirstWith : failAlwaysWith;
                    if (failure is not null)
                    {
                        if (_stored is not null && deleteIsApplied?.Invoke() == true)
                        {
                            _stored.Status = new InstanceStatus { IsHardDeleted = true };
                        }

                        throw failure;
                    }

                    onDelete?.Invoke();
                    return Task.FromResult(
                        new InstanceMutationWithStorageMetadata(CreateInstance(), StorageVersionMetadata.Empty)
                    );
                }
            );
    }

    private Instance CreateInstance(ProcessStatus processStatus = ProcessStatus.Processing) =>
        new()
        {
            Id = $"{InstanceOwnerPartyId}/{_instanceGuid}",
            AppId = Namespace,
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = InstanceOwnerPartyId.ToString() },
            Process = new ProcessState { StartEvent = "StartEvent_1", Status = processStatus },
            Data = [],
        };

    /// <summary>
    /// A fake clock that jumps to each timer's due time as the timer is created, so that a polling wait runs its
    /// whole schedule without real delays.
    /// </summary>
    private sealed class TimeSkippingTimeProvider : FakeTimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Advance(dueTime);
            }
            return timer;
        }
    }
}
