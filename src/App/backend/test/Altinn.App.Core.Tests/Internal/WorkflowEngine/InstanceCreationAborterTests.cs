using System.Net;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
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

    [Fact]
    public async Task Abort_FailedWorkflow_DeletesTheInstanceThenAbandonsTheWorkflow()
    {
        var calls = new List<string>();
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupDelete(() => calls.Add("delete"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(["delete", "abandon"], calls);
        (
            StorageInstanceMutationRequest mutation,
            StorageWritePreconditions? preconditions,
            StorageAuthenticationMethod? authentication
        ) = Assert.Single(_deletes);
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), authentication);
        Assert.True(mutation.DeleteInstance?.Hard);
        Assert.Equal(ProcessStatus.Processing, mutation.ExpectedProcessStatus);
        Assert.Null(mutation.ProcessState);
        Assert.Equal(7, preconditions?.InstanceVersion);
        Assert.Equal(3, preconditions?.ProcessStateVersion);
        Assert.True(Guid.TryParse(preconditions?.IdempotencyKey, out _));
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
        SetupDelete(() => calls.Add("delete"));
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
        SetupDelete();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("still active", null, HttpStatusCode.Conflict));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(7, Assert.Single(_deletes).Preconditions?.InstanceVersion);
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
        SetupDelete();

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
        SetupDelete();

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
        SetupDelete();

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, result.Outcome);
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
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_SomeoneElseResumedTheStoppedWorkflowFirst_GoesByWhatTheWorkflowIsNow(bool completed)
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
                    new HttpRequestException("not resumable", null, HttpStatusCode.Conflict)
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
        SetupDelete();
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
        SetupDelete();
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
        SetupDelete();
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

    [Fact]
    public async Task Abort_LateWriteMovesTheVersions_DeletesFromAFreshRead()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        _instanceClient
            .SetupSequence(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(CreateInstance(), new StorageVersionMetadata(7, 3)))
            .ReturnsAsync(new InstanceWithStorageMetadata(CreateInstance(), new StorageVersionMetadata(8, 3)));
        SetupDelete(failFirstWith: new PlatformHttpException(HttpStatusCode.PreconditionFailed, "version mismatch"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal([7, 8], _deletes.Select(delete => delete.Preconditions?.InstanceVersion));
    }

    [Fact]
    public async Task Abort_StorageRefusesTheDelete_KeepsTheWorkflowAsFailed()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupDelete(failFirstWith: new PlatformHttpException(HttpStatusCode.Forbidden, "forbidden"));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, result.Outcome);
        _engine.Verify(
            c => c.AbandonWorkflow(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never
        );
    }

    [Fact]
    public async Task Abort_InstanceWasNeverClaimed_DeletesItAsIdleAndAsTheCaller()
    {
        _workflowSteps = [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Failed)];
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 2, ProcessStateVersion: 1), ProcessStatus.Idle);
        SetupDelete();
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
        SetupDelete();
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
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance deleted = CreateInstance();
        deleted.Status = new InstanceStatus { IsHardDeleted = true };
        _instanceClient
            .SetupSequence(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(CreateInstance(), new StorageVersionMetadata(7, 3)))
            .ReturnsAsync(new InstanceWithStorageMetadata(deleted, new StorageVersionMetadata(8, 4)));
        SetupDelete(failFirstWith: new PlatformHttpException(HttpStatusCode.BadGateway, "no answer"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Single(_deletes);
        _engine.Verify(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Abort_StorageDidNotAnswerTheDelete_DeletesFromAFreshRead()
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        SetupStoredInstance(new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3));
        SetupDelete(failFirstWith: new HttpRequestException("connection reset"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(2, _deletes.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Abort_StorageNeverAnswersTheDelete_ReportsWhatTheLastReadShows(bool lastDeleteWasApplied)
    {
        SetupWorkflowStatuses(PersistentItemStatus.Failed);
        Instance afterTheLastDelete = CreateInstance();
        afterTheLastDelete.Status = new InstanceStatus { IsHardDeleted = lastDeleteWasApplied };
        var kept = new InstanceWithStorageMetadata(CreateInstance(), new StorageVersionMetadata(7, 3));
        _instanceClient
            .SetupSequence(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(kept)
            .ReturnsAsync(kept)
            .ReturnsAsync(kept)
            .ReturnsAsync(new InstanceWithStorageMetadata(afterTheLastDelete, new StorageVersionMetadata(8, 4)));
        SetupDelete(failAlwaysWith: new PlatformHttpException(HttpStatusCode.ServiceUnavailable, "no answer"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(
            lastDeleteWasApplied ? InstanceCreationAbortOutcome.Deleted : InstanceCreationAbortOutcome.NotDeleted,
            result.Outcome
        );
        Assert.Equal(3, _deletes.Count);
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
        SetupDelete(() => calls.Add("delete"));
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));

        InstanceCreationAbortResult result = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, result.Outcome);
        Assert.Equal(["cancel", "delete", "abandon"], calls);
    }

    private InstanceCreationAborter CreateAborter() =>
        new(
            _engine.Object,
            _instanceClient.Object,
            _mutationClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<InstanceCreationAborter>.Instance,
            new TimeSkippingTimeProvider()
        )
        {
            WorkflowStopTimeoutMs = 1_000,
        };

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
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(stored, versions));
        return stored;
    }

    private void SetupDelete(Action? onDelete = null, Exception? failFirstWith = null, Exception? failAlwaysWith = null)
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
                    _deletes.Add((mutation, preconditions, authentication));
                    if (failFirstWith is not null && _deletes.Count == 1)
                    {
                        throw failFirstWith;
                    }

                    if (failAlwaysWith is not null)
                    {
                        throw failAlwaysWith;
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
