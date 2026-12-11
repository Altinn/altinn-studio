using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Auth;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Infrastructure.Clients.Secrets;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Authentication;
using Altinn.App.Core.Internal.WorkflowEngine.Commands;
using Altinn.App.Core.Internal.WorkflowEngine.Commands.ProcessNext.TaskStart;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Process;
using Altinn.App.Tests.Common.Auth;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public partial class WorkflowEngineServiceTests
{
    private const string Org = "ttd";
    private const string App = "test-app";
    private const string Namespace = $"{Org}/{App}";

    [Theory]
    [InlineData("Completed")]
    [InlineData("Failed")]
    [InlineData("Processing")]
    [InlineData("Waiting")]
    public async Task EnqueueAndWaitForProcessNext_AcquireAnchorWaitsForContinuation(string status)
    {
        var continuationStatus = Enum.Parse<PersistentItemStatus>(status);
        var instance = CreateInstance(Guid.NewGuid());
        var versions = new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 2);
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        Guid acquireId = Guid.NewGuid();
        Guid continuationId = Guid.NewGuid();
        var createdAt = DateTimeOffset.UtcNow;
        var acquire = CreateWorkflowStatus(
            createdAt,
            databaseId: acquireId,
            steps: [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed)]
        );
        var continuation = CreateWorkflowStatus(
            createdAt.AddMilliseconds(1),
            continuationStatus,
            databaseId: continuationId,
            steps:
            [
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(ExecuteServiceTask.Key, continuationStatus),
            ]
        );
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    collectionKey,
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<string, string, string?, WorkflowEnqueueRequest, CancellationToken>(
                (_, _, _, request, _) =>
                    Assert.Equal(
                        ProcessingStatusAcquirer.Key,
                        Assert.Single(Assert.Single(request.Workflows).Steps).OperationId
                    )
            )
            .ReturnsAsync(
                new WorkflowEnqueueResponse.Accepted
                {
                    Workflows = [new WorkflowResult { DatabaseId = acquireId, Namespace = Namespace }],
                }
            );
        // The budget is longer than the stream's five seconds between snapshots, so the second snapshot always
        // arrives within it.
        var time = new FakeTimeProvider();
        int snapshots = 0;
        ServeEventStream(
            client,
            collectionKey,
            () =>
                CreateCollection(
                    collectionKey,
                    continuationId,
                    ++snapshots == 1 ? PersistentItemStatus.Processing : continuationStatus
                ),
            time
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([acquire, continuation]);
        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, versions));
        var service = CreateService(client, instanceClient.Object, timeProvider: time);
        service.WorkflowWaitTimeoutMs = 8_000;
        var result = await RunOnFakeClock(
            time,
            () =>
                service.EnqueueAndWaitForProcessNext(
                    instance,
                    versions,
                    "state",
                    CreateProcessStateChange(instance),
                    language: null
                )
        );
        Assert.Equal(continuationStatus == PersistentItemStatus.Waiting, result.Parked);
        Assert.True(snapshots >= 2);
        switch (continuationStatus)
        {
            case PersistentItemStatus.Completed:
                Assert.Null(result.Failure);
                break;
            case PersistentItemStatus.Failed:
                Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure!.WorkflowFailure.Kind);
                Assert.Equal(continuationId, result.Failure.WorkflowFailure.WorkflowId);
                Assert.True(result.Failure.ProcessStateCommitted);
                Assert.DoesNotContain(continuation.Steps, step => step.OperationId == ProcessingStatusAcquirer.Key);
                continuationStatus = PersistentItemStatus.Completed;
                continuation = continuation with
                {
                    OverallStatus = PersistentItemStatus.Completed,
                    Steps =
                    [
                        CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                        CreateStep(ExecuteServiceTask.Key, PersistentItemStatus.Completed),
                    ],
                };
                client
                    .Setup(c =>
                        c.ListWorkflows(
                            Namespace,
                            collectionKey,
                            It.IsAny<Dictionary<string, string>?>(),
                            It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                            It.IsAny<CancellationToken>()
                        )
                    )
                    .ReturnsAsync([acquire, continuation]);
                client
                    .Setup(c => c.ResumeWorkflow(Namespace, continuationId, true, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ResumeWorkflowResponse(continuationId, DateTimeOffset.UtcNow, []));
                var resumed = await RunOnFakeClock(
                    time,
                    () => service.ResumeAndWaitForWorkflow(instance, continuationId)
                );
                Assert.Null(resumed.Failure);
                client.Verify(
                    c => c.ResumeWorkflow(Namespace, continuationId, true, It.IsAny<CancellationToken>()),
                    Times.Once
                );
                client.Verify(
                    c =>
                        c.EnqueueWorkflows(
                            Namespace,
                            It.IsAny<string>(),
                            collectionKey,
                            It.IsAny<WorkflowEnqueueRequest>(),
                            It.IsAny<CancellationToken>()
                        ),
                    Times.Once
                );
                break;
            case PersistentItemStatus.Processing:
                Assert.Equal(WorkflowFailureKind.Timeout, result.Failure!.WorkflowFailure.Kind);
                Assert.True(result.Failure.ProcessStateCommitted);
                client.Verify(
                    c =>
                        c.ListWorkflows(
                            Namespace,
                            collectionKey,
                            It.IsAny<Dictionary<string, string>?>(),
                            It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                            It.IsAny<CancellationToken>()
                        ),
                    Times.AtLeastOnce
                );
                break;
            case PersistentItemStatus.Waiting:
                // The deferring task parks the chain, and the wait releases on the first snapshot that shows it.
                Assert.Null(result.Failure);
                Assert.Equal(2, snapshots);
                break;
        }
    }

    [Theory]
    [InlineData("matching")]
    [InlineData("wrong-key")]
    [InlineData("wrong-dependency")]
    [InlineData("wrong-collection")]
    [InlineData("wrong-namespace")]
    [InlineData("wrong-source-task")]
    [InlineData("wrong-source-flow")]
    [InlineData("missing-source-flow")]
    [InlineData("auxiliary")]
    [InlineData("abandoned")]
    [InlineData("ambiguous")]
    [InlineData("missing")]
    [InlineData("detail-missing")]
    [InlineData("detail-abandoned")]
    [InlineData("detail-source-flow-changed")]
    public async Task EnqueueDependentProcessNext_ConflictRecoversOnlyItsUnambiguousAcceptedContinuation(
        string scenario
    )
    {
        var instance = CreateInstance(Guid.NewGuid());
        var change = CreateProcessStateChange(instance);
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        string key = Guid.NewGuid().ToString(); // The mailbox path supplies the executing step's key.
        Guid parentId = Guid.NewGuid();
        var accepted = new WorkflowStatusResponse
        {
            DatabaseId = Guid.NewGuid(),
            Namespace = Namespace,
            CollectionKey = collectionKey,
            IdempotencyKey = key,
            OperationId = "Process next: Task_1 -> Task_2",
            CreatedAt = DateTimeOffset.UtcNow,
            OverallStatus = PersistentItemStatus.Enqueued,
            Role = WorkflowRole.Primary,
            Dependencies = new Dictionary<Guid, PersistentItemStatus> { [parentId] = PersistentItemStatus.Processing },
            Labels = ProcessNextRequestFactory.CreateProcessNextLabels(
                new InstanceIdentifier(instance),
                change.OldProcessState?.CurrentTask,
                change.NewProcessState?.CurrentTask?.ElementId
            ),
            Steps = [],
        };
        var candidate = scenario switch
        {
            "wrong-key" => accepted with { IdempotencyKey = "another-key" },
            "wrong-dependency" => accepted with
            {
                Dependencies = new Dictionary<Guid, PersistentItemStatus>
                {
                    [Guid.NewGuid()] = PersistentItemStatus.Processing,
                },
            },
            "wrong-collection" => accepted with { CollectionKey = "another-collection" },
            "wrong-namespace" => accepted with { Namespace = "another/app" },
            "wrong-source-task" => accepted with
            {
                Labels = new(accepted.Labels ?? [])
                {
                    [ProcessNextRequestFactory.ProcessNextSourceTaskLabel] = "other-task",
                },
            },
            "wrong-source-flow" => accepted with
            {
                Labels = new(accepted.Labels ?? []) { [ProcessNextRequestFactory.ProcessNextSourceFlowLabel] = "99" },
            },
            "missing-source-flow" => accepted with
            {
                Labels = new() { [ProcessNextRequestFactory.ProcessNextSourceTaskLabel] = "Task_1" },
            },
            "auxiliary" => accepted with { Role = WorkflowRole.Auxiliary },
            "abandoned" => accepted with { OverallStatus = PersistentItemStatus.Abandoned },
            _ => accepted,
        };
        IReadOnlyList<WorkflowStatusResponse> candidates = scenario switch
        {
            "missing" => [],
            "ambiguous" => [candidate, candidate with { DatabaseId = Guid.NewGuid() }],
            // Abandoned rows retain their old keys after those keys become reusable.
            "matching" =>
            [
                candidate,
                candidate with
                {
                    DatabaseId = Guid.NewGuid(),
                    OverallStatus = PersistentItemStatus.Abandoned,
                },
            ],
            _ => [candidate],
        };
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        var conflict = new HttpRequestException("Conflict", null, HttpStatusCode.Conflict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    key,
                    collectionKey,
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(conflict);
        client
            .Setup(c => c.ListWorkflows(Namespace, collectionKey, null, null, It.IsAny<CancellationToken>()))
            // The engine's list endpoint does not load dependencies.
            .ReturnsAsync(candidates.Select(w => w with { Dependencies = null }).ToArray());
        client
            .Setup(c => c.GetWorkflow(Namespace, candidate.DatabaseId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                scenario switch
                {
                    "detail-missing" => null,
                    "detail-abandoned" => candidate with { OverallStatus = PersistentItemStatus.Abandoned },
                    "detail-source-flow-changed" => candidate with
                    {
                        Labels = new(candidate.Labels ?? [])
                        {
                            [ProcessNextRequestFactory.ProcessNextSourceFlowLabel] = "99",
                        },
                    },
                    _ => candidate,
                }
            );
        var service = CreateService(client, Mock.Of<IInstanceClientWithStorageMetadata>());
        Task<Guid> Enqueue() =>
            service.EnqueueDependentProcessNext(
                instance,
                change,
                parentId,
                collectionKey,
                "state",
                new Altinn.App.Core.Internal.WorkflowEngine.Models.AppCommand.Actor(),
                idempotencyKey: key
            );
        if (scenario == "matching")
            Assert.Equal(accepted.DatabaseId, await Enqueue());
        else
            Assert.Same(conflict, await Assert.ThrowsAsync<HttpRequestException>(Enqueue));
    }

    [Fact]
    public async Task EnqueueAndWaitForWorkflow_ChainStartThatDoesNotClaimTheInstance_IsRefusedBeforeTheEngineSeesIt()
    {
        var instance = CreateInstance(Guid.NewGuid());
        var envelope = new WorkflowEnqueueEnvelope(
            new WorkflowEnqueueRequest
            {
                Workflows =
                [
                    new WorkflowRequest
                    {
                        OperationId = "Process next: Task_1 -> Task_2",
                        Steps =
                        [
                            new StepRequest
                            {
                                OperationId = CommitProcessState.Key,
                                Command = CommandDefinition.Create(
                                    "app",
                                    new AppCommandData { CommandKey = CommitProcessState.Key }
                                ),
                            },
                        ],
                    },
                ],
            },
            Namespace,
            IdempotencyKey: "key",
            CollectionKey: new InstanceIdentifier(instance).InstanceGuid.ToString()
        );
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        var service = CreateService(client, Mock.Of<IInstanceClientWithStorageMetadata>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.EnqueueAndWaitForWorkflow(instance, () => Task.FromResult(envelope), CancellationToken.None)
        );
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public void CreateProcessNextIdempotencyKey_UsesExactInstanceGuidAndAuthoritativeVersion()
    {
        Guid instanceGuid = Guid.Parse("173a5bda-f76c-454c-840f-dea11a0c98b9");
        var instance = CreateInstance(instanceGuid);

        string key = WorkflowEngineService.CreateProcessNextIdempotencyKey(
            instance,
            new StorageVersionMetadata(InstanceVersion: 42, ProcessStateVersion: 7)
        );

        Assert.Equal($"process-next-operation-{instanceGuid:N}-42", key);
    }

    [Fact]
    public void CreateProcessNextIdempotencyKey_SameSnapshotIgnoresTaskFlowAndActionContent()
    {
        Guid instanceGuid = Guid.NewGuid();
        var original = CreateInstance(instanceGuid);
        original.Process = new ProcessState
        {
            CurrentTask = new ProcessElementInfo { ElementId = "Task_A", Flow = 2 },
        };
        var sameSnapshotDifferentTransitionContent = CreateInstance(instanceGuid);
        sameSnapshotDifferentTransitionContent.Process = new ProcessState
        {
            CurrentTask = new ProcessElementInfo { ElementId = "Task_B", Flow = 99 },
        };
        var versions = new StorageVersionMetadata(InstanceVersion: 11, ProcessStateVersion: 3);

        string originalKey = WorkflowEngineService.CreateProcessNextIdempotencyKey(original, versions);
        string changedContentKey = WorkflowEngineService.CreateProcessNextIdempotencyKey(
            sameSnapshotDifferentTransitionContent,
            versions
        );

        Assert.Equal(originalKey, changedContentKey);
    }

    [Fact]
    public void CreateProcessNextIdempotencyKey_ChangesForDifferentInstanceOrVersion()
    {
        var first = CreateInstance(Guid.NewGuid());
        var second = CreateInstance(Guid.NewGuid());

        string firstVersion = WorkflowEngineService.CreateProcessNextIdempotencyKey(
            first,
            new StorageVersionMetadata(InstanceVersion: 5)
        );
        string nextVersion = WorkflowEngineService.CreateProcessNextIdempotencyKey(
            first,
            new StorageVersionMetadata(InstanceVersion: 6)
        );
        string otherInstance = WorkflowEngineService.CreateProcessNextIdempotencyKey(
            second,
            new StorageVersionMetadata(InstanceVersion: 5)
        );

        Assert.NotEqual(firstVersion, nextVersion);
        Assert.NotEqual(firstVersion, otherInstance);
    }

    [Fact]
    public void CreateDependentWorkflowIdempotencyKey_RemainsWorkflowBased()
    {
        Guid workflowId = Guid.NewGuid();

        Assert.Equal(
            $"process-next-dependent-{workflowId:N}",
            WorkflowEngineService.CreateDependentWorkflowIdempotencyKey(workflowId)
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnqueueAndWait_EngineIdempotencyConflictIsDefinitiveNotAccepted(bool processNext)
    {
        // Another call on the same instance version already submitted a different body. The strict client fails the
        // test if the call looks for that workflow or waits on it instead of refusing.
        var instance = CreateInstance(Guid.NewGuid());
        var versions = new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4);
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new HttpRequestException("idempotency conflict", null, HttpStatusCode.Conflict));
        var service = CreateService(client, Mock.Of<IInstanceClientWithStorageMetadata>());

        WorkflowSubmissionFailedException exception = await Assert.ThrowsAsync<WorkflowSubmissionFailedException>(() =>
            processNext
                ? service.EnqueueAndWaitForProcessNext(
                    instance,
                    versions,
                    "state",
                    CreateProcessStateChange(instance),
                    language: null
                )
                : service.EnqueueAndWaitForInitialProcessState(instance, versions, CreateProcessStateChange(instance))
        );

        Assert.Equal(WorkflowSubmissionFailureKind.NotAccepted, exception.Kind);
        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnqueueAndWaitForInitialProcessState_GivesOnlyTheInstantiationWorkflowADeadline(
        bool isInstantiation
    )
    {
        var now = new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
        var instance = CreateInstance(Guid.NewGuid());
        var versions = new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4);
        WorkflowEnqueueRequest? enqueued = null;
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<string, string, string?, WorkflowEnqueueRequest, CancellationToken>(
                (_, _, _, request, _) => enqueued = request
            )
            .ThrowsAsync(new HttpRequestException("idempotency conflict", null, HttpStatusCode.Conflict));
        var service = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            timeProvider: new FakeTimeProvider(now)
        );

        await Assert.ThrowsAsync<WorkflowSubmissionFailedException>(() =>
            service.EnqueueAndWaitForInitialProcessState(
                instance,
                versions,
                CreateProcessStateChange(instance),
                isInstantiation: isInstantiation
            )
        );

        Assert.NotNull(enqueued);
        Assert.Equal(
            isInstantiation ? now.Add(WorkflowEngineService.InstantiationDeadline) : null,
            Assert.Single(enqueued.Workflows).Deadline
        );
        Assert.True(
            WorkflowEngineService.InstantiationDeadline < TimeSpan.FromMilliseconds(service.WorkflowWaitTimeoutMs)
        );
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_SameVersionReusesKeyWhileTransitionAndActorRemainInRequest()
    {
        var instance = CreateInstance(Guid.NewGuid());
        var versions = new StorageVersionMetadata(InstanceVersion: 9, ProcessStateVersion: 4);
        var keys = new List<string>();
        var requests = new List<WorkflowEnqueueRequest>();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<string, string, string?, WorkflowEnqueueRequest, CancellationToken>(
                (_, key, _, request, _) =>
                {
                    keys.Add(key);
                    requests.Add(request);
                }
            )
            .ThrowsAsync(new HttpRequestException("idempotency conflict", null, HttpStatusCode.Conflict));
        var firstActorService = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            TestAuthentication.GetUserAuthentication(userId: 1337, userPartyId: 501337)
        );
        var secondActorService = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            TestAuthentication.GetUserAuthentication(userId: 2448, userPartyId: 502448)
        );
        ProcessStateChange firstTransition = CreateProcessStateChange(instance);
        ProcessStateChange secondTransition = CreateProcessStateChange(instance);
        secondTransition.NewProcessState!.CurrentTask = new ProcessElementInfo
        {
            ElementId = "Task_with_different_action_and_flow",
            AltinnTaskType = "signing",
            Flow = 99,
        };
        secondTransition.Events =
        [
            new InstanceEvent
            {
                InstanceId = instance.Id,
                EventType = "process:next",
                AdditionalInfo = "different-action",
            },
        ];

        await Assert.ThrowsAsync<WorkflowSubmissionFailedException>(() =>
            firstActorService.EnqueueAndWaitForInitialProcessState(instance, versions, firstTransition)
        );
        int secondActorsFirstRequest = requests.Count;
        await Assert.ThrowsAsync<WorkflowSubmissionFailedException>(() =>
            secondActorService.EnqueueAndWaitForInitialProcessState(instance, versions, secondTransition)
        );

        WorkflowEnqueueRequest first = requests[0];
        WorkflowEnqueueRequest second = requests[secondActorsFirstRequest];
        Assert.Single(keys.Distinct(StringComparer.Ordinal));
        Assert.Equal($"process-next-operation-{new InstanceIdentifier(instance).InstanceGuid:N}-9", keys[0]);
        Assert.NotEqual(JsonSerializer.Serialize(first), JsonSerializer.Serialize(second));
        Assert.NotEqual(TokenActor(first).UserId, TokenActor(second).UserId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task EnqueueAndWaitForInitialProcessState_AmbiguousInitialRetryReusesVersionKeyWithoutLockToken(
        bool isInstantiation,
        bool loseAcknowledgment
    )
    {
        Guid instanceGuid = Guid.NewGuid();
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(instanceGuid);
        var versions = new StorageVersionMetadata(InstanceVersion: 17, ProcessStateVersion: 5);
        var refreshedInstance = CreateInstanceOnTask("Task_2", instanceGuid);
        var refreshedVersions = new StorageVersionMetadata(InstanceVersion: 18, ProcessStateVersion: 6);
        ProcessStateChange transition = CreateProcessStateChange(instance);
        string collectionKey = instanceGuid.ToString();
        var keys = new List<string>();
        var requests = new List<WorkflowEnqueueRequest>();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    collectionKey,
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .Callback<string, string, string?, WorkflowEnqueueRequest, CancellationToken>(
                (_, key, _, request, _) =>
                {
                    keys.Add(key);
                    requests.Add(request);
                }
            )
            .Returns(() =>
                loseAcknowledgment && keys.Count == 1
                    ? Task.FromException<WorkflowEnqueueResponse.Accepted>(new HttpRequestException("Response lost"))
                    : Task.FromResult(
                        new WorkflowEnqueueResponse.Accepted
                        {
                            Workflows = [new WorkflowResult { DatabaseId = workflowId, Namespace = Namespace }],
                        }
                    )
            );
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Completed)
        );
        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(refreshedInstance, refreshedVersions));
        WorkflowEngineService service = CreateService(client, instanceClient.Object);
        Task<ProcessNextWorkflowResult> Submit() =>
            service.EnqueueAndWaitForInitialProcessState(
                instance,
                versions,
                transition,
                state: "same-signed-state",
                isInstantiation: isInstantiation
            );

        if (loseAcknowledgment)
        {
            // Without an answer the call cannot tell whether the workflow exists; the retry joins it if it does.
            WorkflowSubmissionFailedException exception = await Assert.ThrowsAsync<WorkflowSubmissionFailedException>(
                Submit
            );
            Assert.Equal(WorkflowSubmissionFailureKind.Unknown, exception.Kind);
        }
        else
        {
            ProcessNextWorkflowResult first = await Submit();
            Assert.Null(first.Failure);
            Assert.Same(refreshedInstance, first.Instance);
            Assert.Equal(refreshedVersions, first.InstanceVersions);
        }
        ProcessNextWorkflowResult retry = await Submit();

        Assert.Null(retry.Failure);
        Assert.Same(refreshedInstance, retry.Instance);
        Assert.Equal(refreshedVersions, retry.InstanceVersions);
        Assert.Equal(2, keys.Count);
        Assert.Single(keys.Distinct(StringComparer.Ordinal));
        Assert.Equal($"process-next-operation-{instanceGuid:N}-17", keys[0]);
        Assert.All(requests, request => Assert.False(request.Context!.Value.TryGetProperty("lockToken", out _)));
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_FailureAfterAcquireRemainsResumable()
    {
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        var versions = new StorageVersionMetadata(InstanceVersion: 12, ProcessStateVersion: 8);
        WorkflowStatusResponse failedWorkflow = CreateFailedWorkflow(
            workflowId,
            CommitProcessState.Key,
            processingOrder: 1,
            httpStatusCode: StatusCodes.Status500InternalServerError,
            wasRetryable: true,
            precedingCompletedAcquire: true
        );
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Failed)
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([failedWorkflow]);
        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, versions));
        var service = CreateService(client, instanceClient.Object);

        ProcessNextWorkflowResult result = await service.ResumeAndWaitForWorkflow(instance, workflowId);

        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
        Assert.Equal("resumeWorkflow", result.Failure?.WorkflowFailure.RetryAction);
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_ResumesWithCascade()
    {
        // Arrange
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));

        // Collection head is already terminal (Completed) so the wait exits on the first snapshot.
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Completed)
        );

        var versions = new StorageVersionMetadata(InstanceVersion: 17, ProcessStateVersion: 9);
        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, versions));

        // ProcessNextRequestFactory is not exercised on the resume path, so it can be left null here.
        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        // Act
        ProcessNextWorkflowResult result = await service.ResumeAndWaitForWorkflow(
            instance,
            workflowId,
            CancellationToken.None
        );

        // Assert
        Assert.Null(result.Failure);
        Assert.Equal(versions, result.InstanceVersions);
        client.Verify(
            c => c.ResumeWorkflow(Namespace, workflowId, true, It.IsAny<CancellationToken>()),
            Times.Once,
            "the resume path must cascade so dependency-failed process continuations are reset alongside the parent"
        );
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_ParkedWaitingChain_ReleasesEarlyAsCommittedSuccess()
    {
        // A chain whose only active workflow is Waiting is parked on a deferring service task and may
        // stay parked for its whole wait budget. The wait must release with the ordinary success shape
        // (deferral is post-commit, so the instance already carries the committed target task) on the
        // first observation, so the task's page takes over at once instead of the request holding the
        // user on the loading view.
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Waiting)
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow,
                    status: PersistentItemStatus.Waiting,
                    databaseId: workflowId,
                    steps:
                    [
                        CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                        CreateStep("ExecuteServiceTask", PersistentItemStatus.Waiting),
                    ]
                ),
            ]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        ProcessNextWorkflowResult result = await service.ResumeAndWaitForWorkflow(
            instance,
            workflowId,
            CancellationToken.None
        );

        Assert.Null(result.Failure);
        Assert.True(result.Parked);
        client.Verify(
            c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                ),
            Times.Once
        );
        client.Verify(
            c => c.StreamCollectionEvents(Namespace, collectionKey, It.IsAny<CancellationToken>()),
            Times.Once,
            "a parked chain releases on the first snapshot that shows it, without waiting"
        );
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_ParkedUncommittedChain_FallsThroughToTimeout()
    {
        // Defensive guard on the parked release: deferral is post-commit by construction today, but if
        // a pre-commit step ever learns to defer, the wait must NOT release with a success carrying a
        // process state that was never persisted — it falls through to the ordinary timeout instead.
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var time = new FakeTimeProvider();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Waiting),
            time
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow,
                    status: PersistentItemStatus.Waiting,
                    databaseId: workflowId,
                    steps: [CreateStep("SomePreCommitStep", PersistentItemStatus.Waiting)]
                ),
            ]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            time
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await RunOnFakeClock(
            time,
            () => service.ResumeAndWaitForWorkflow(instance, workflowId, CancellationToken.None)
        );

        Assert.NotNull(result.Failure);
        Assert.Equal(WorkflowFailureKind.Timeout, result.Failure.WorkflowFailure.Kind);
        Assert.False(result.Failure.ProcessStateCommitted);
        Assert.False(result.Parked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResumeAndWaitForWorkflow_ChainSettlesAfterTheLastSnapshot_ReportsItAsSettledNotATimeout(
        bool failed
    )
    {
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var time = new FakeTimeProvider();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Processing),
            time
        );
        WorkflowStatusResponse settled = failed
            ? CreateFailedWorkflow(
                workflowId,
                CommonTaskInitialization.Key,
                processingOrder: 1,
                httpStatusCode: StatusCodes.Status422UnprocessableEntity,
                wasRetryable: false
            )
            : CreateWorkflowStatus(DateTimeOffset.UtcNow, databaseId: workflowId);
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([settled]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            time
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await RunOnFakeClock(
            time,
            () => service.ResumeAndWaitForWorkflow(instance, workflowId, CancellationToken.None)
        );

        if (failed)
        {
            Assert.NotNull(result.Failure);
            Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure.WorkflowFailure.Kind);
            Assert.Equal(CommonTaskInitialization.Key, result.Failure.WorkflowFailure.StepOperationId);
        }
        else
        {
            Assert.Null(result.Failure);
        }
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_LaterStageWorkflowThatDefersAfterResume_ReleasesEarlyAsParked()
    {
        // Every service task item after the first runs in a workflow of its own, so a failed later
        // stage (eFormidling's delivery poll, after SendShipment) is resumed in a workflow that holds no
        // CommitProcessState step. The transition committed in the primary workflow, which is older than the
        // resumed one and so outside the scoped chain. When the resumed stage defers, as a poll does, the
        // chain is parked exactly as after a first process/next, and the wait must release at once rather
        // than hold process/resume for its whole budget and report a timeout.
        Guid primaryWorkflowId = Guid.NewGuid();
        Guid stageWorkflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var time = new FakeTimeProvider();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, stageWorkflowId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(stageWorkflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, stageWorkflowId, PersistentItemStatus.Waiting)
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow.AddSeconds(-1),
                    status: PersistentItemStatus.Completed,
                    databaseId: primaryWorkflowId,
                    steps:
                    [
                        CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                        CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Completed),
                    ]
                ),
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow,
                    status: PersistentItemStatus.Waiting,
                    databaseId: stageWorkflowId,
                    steps: [CreateStep($"{ExecuteServiceTask.Key}: 1", PersistentItemStatus.Waiting)]
                ),
            ]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            time
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await RunOnFakeClock(
            time,
            () => service.ResumeAndWaitForWorkflow(instance, stageWorkflowId, CancellationToken.None)
        );

        Assert.Null(result.Failure);
        Assert.True(result.Parked);
        client.Verify(
            c => c.StreamCollectionEvents(Namespace, collectionKey, It.IsAny<CancellationToken>()),
            Times.Once,
            "a parked chain releases on the first snapshot that shows it, without waiting"
        );
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_LaterStageWorkflowThatFailsAgain_ReportsTheCommittedProcess()
    {
        // A resumed later stage that fails again reports its failure together with the process state, which its
        // transition committed in an older workflow.
        Guid primaryWorkflowId = Guid.NewGuid();
        Guid stageWorkflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var time = new FakeTimeProvider();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, stageWorkflowId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(stageWorkflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, stageWorkflowId, PersistentItemStatus.Failed)
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow.AddSeconds(-1),
                    status: PersistentItemStatus.Completed,
                    databaseId: primaryWorkflowId,
                    steps:
                    [
                        CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                        CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Completed),
                    ]
                ),
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow,
                    status: PersistentItemStatus.Failed,
                    databaseId: stageWorkflowId,
                    steps: [CreateStep($"{ExecuteServiceTask.Key}: 1", PersistentItemStatus.Failed)]
                ),
            ]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            time
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await RunOnFakeClock(
            time,
            () => service.ResumeAndWaitForWorkflow(instance, stageWorkflowId, CancellationToken.None)
        );

        Assert.NotNull(result.Failure);
        Assert.True(result.Failure.ProcessStateCommitted);
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_TransitionThatFailsAgainBeforeItsCommit_ReportsNoCommittedProcess()
    {
        // A transition's own workflow plans its first service task step after the commit. Failing before the
        // commit, it holds that step unrun, and must not count as a workflow that only runs after a commit.
        Guid workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var time = new FakeTimeProvider();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, workflowId, true, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(workflowId, DateTimeOffset.UtcNow, []));
        ServeEventStream(
            client,
            collectionKey,
            () => CreateCollection(collectionKey, workflowId, PersistentItemStatus.Failed)
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateWorkflowStatus(
                    DateTimeOffset.UtcNow,
                    status: PersistentItemStatus.Failed,
                    databaseId: workflowId,
                    steps:
                    [
                        CreateStep("SomePreCommitStep", PersistentItemStatus.Failed),
                        CreateStep(CommitProcessState.Key, PersistentItemStatus.Enqueued),
                        CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Enqueued),
                    ]
                ),
            ]);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, StorageVersionMetadata.Empty));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            time
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await RunOnFakeClock(
            time,
            () => service.ResumeAndWaitForWorkflow(instance, workflowId, CancellationToken.None)
        );

        Assert.NotNull(result.Failure);
        Assert.False(result.Failure.ProcessStateCommitted);
    }

    [Fact]
    public void ExtractCallbackErrorDetail_WhenMessageEmbedsProblemDetails_ReturnsTheDetail()
    {
        // The engine wraps a failed app callback as "<prose>: {ProblemDetails json}"; the embedded
        // detail is the human-readable reason and is what should surface to the end user.
        const string engineMessage =
            "AppCommand failed with client error UnprocessableEntity: "
            + "{\"title\":\"ServiceTaskFailedException\",\"status\":422,\"detail\":"
            + "\"Service task 'fail' failed: Form data requested the service task to fail.\",\"nonRetryable\":true}";

        string detail = WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage);

        Assert.Equal("Service task 'fail' failed: Form data requested the service task to fail.", detail);
    }

    [Theory]
    [InlineData("The workflow's deadline 2026-12-11T15:40:37.0000000+00:00 comes before the next attempt. ")]
    [InlineData(
        "The workflow's deadline 2026-12-11T15:40:37.0000000+00:00 passed before the step could run. "
            + "The step's last attempt failed: "
    )]
    public void ExtractCallbackErrorDetail_WhenTheDeadlineStoppedTheStep_ReturnsTheCallbacksDetail(string prefix)
    {
        string engineMessage =
            prefix
            + "AppCommand execution failed with status code InternalServerError: "
            + "{\"title\":\"Internal Server Error\",\"status\":500,\"detail\":\"Scenario task start keeps failing.\"}";

        Assert.Equal(
            "Scenario task start keeps failing.",
            WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage)
        );
    }

    [Fact]
    public void ExtractCallbackErrorDetail_WhenMessageHasNoJson_ReturnsMessageUnchanged()
    {
        const string engineMessage = "AppCommand failed with client error BadRequest: <no body content>";

        Assert.Equal(engineMessage, WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage));
    }

    [Fact]
    public void ExtractCallbackErrorDetail_WhenEmbeddedJsonIsMalformed_ReturnsMessageUnchanged()
    {
        const string engineMessage = "AppCommand failed with client error BadRequest: {not valid json";

        Assert.Equal(engineMessage, WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage));
    }

    [Fact]
    public void ExtractCallbackErrorDetail_WhenEmbeddedJsonHasNoDetail_ReturnsMessageUnchanged()
    {
        const string engineMessage = "AppCommand failed with client error BadRequest: {\"title\":\"NoDetailHere\"}";

        Assert.Equal(engineMessage, WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage));
    }

    [Fact]
    public void ExtractCallbackErrorDetail_WhenMessageIsPlainProse_ReturnsMessageUnchanged()
    {
        const string engineMessage = "Plain engine failure message";

        Assert.Equal(engineMessage, WorkflowEngineService.ExtractCallbackErrorDetail(engineMessage));
    }

    [Fact]
    public void ScopeToCurrentChain_ExcludesWorkflowsOlderThanTheAnchor()
    {
        var anchorCreatedAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        var older = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        // A stale workflow sharing the anchor's exact timestamp must not leak into the chain -
        // timestamps are not guaranteed unique, so the anchor is matched by id and everything
        // else must be strictly newer.
        var staleSameTimestamp = CreateWorkflowStatus(createdAt: anchorCreatedAt);
        var anchor = CreateWorkflowStatus(createdAt: anchorCreatedAt);
        var dependent = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow);
        var workflows = new[] { older, staleSameTimestamp, anchor, dependent };

        IReadOnlyList<WorkflowStatusResponse> scoped = WorkflowEngineService.ScopeToCurrentChain(
            workflows,
            anchor.DatabaseId
        );

        Assert.Equal([anchor.DatabaseId, dependent.DatabaseId], scoped.Select(w => w.DatabaseId));
    }

    [Fact]
    public void ScopeToCurrentChain_FallsBackToFullListWhenAnchorIsUnknownOrMissing()
    {
        var workflow = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow);
        var workflows = new[] { workflow };

        Assert.Equal(
            [workflow.DatabaseId],
            WorkflowEngineService.ScopeToCurrentChain(workflows, sinceWorkflowId: null).Select(w => w.DatabaseId)
        );
        Assert.Equal(
            [workflow.DatabaseId],
            WorkflowEngineService.ScopeToCurrentChain(workflows, Guid.NewGuid()).Select(w => w.DatabaseId)
        );
    }

    [Fact]
    public void ScopeToCurrentChain_ExcludesAuxiliaryWorkflowsFromTheChain()
    {
        // Auxiliary workflows must never extend the wait or influence
        // failure classification. The same-batch one shares the anchor's timestamp, but a
        // dependent batch's auxiliary workflow is strictly newer than the
        // anchor - only the auxiliary role excludes it.
        var anchorCreatedAt = DateTimeOffset.UtcNow.AddSeconds(-2);
        var anchor = CreateWorkflowStatus(createdAt: anchorCreatedAt);
        var sameBatchAuxiliary = CreateWorkflowStatus(
            createdAt: anchorCreatedAt,
            operationId: "Process next auxiliary: Task_1 -> Task_2",
            status: PersistentItemStatus.Enqueued,
            role: WorkflowRole.Auxiliary
        );
        var dependent = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow);
        var dependentBatchAuxiliary = CreateWorkflowStatus(
            createdAt: DateTimeOffset.UtcNow,
            operationId: "Process next auxiliary: Task_2 -> Task_3",
            status: PersistentItemStatus.Enqueued,
            role: WorkflowRole.Auxiliary
        );
        var workflows = new[] { anchor, sameBatchAuxiliary, dependent, dependentBatchAuxiliary };

        IReadOnlyList<WorkflowStatusResponse> scoped = WorkflowEngineService.ScopeToCurrentChain(
            workflows,
            anchor.DatabaseId
        );

        Assert.Equal([anchor.DatabaseId, dependent.DatabaseId], scoped.Select(w => w.DatabaseId));
    }

    [Fact]
    public void ScopeToCurrentChain_ExcludesAuxiliaryWorkflowsFromTheUnscopedFallback()
    {
        var primaryWorkflow = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow);
        var failedAuxiliary = CreateWorkflowStatus(
            createdAt: DateTimeOffset.UtcNow,
            operationId: "Process next auxiliary: Task_1 -> Task_2",
            status: PersistentItemStatus.Failed,
            role: WorkflowRole.Auxiliary
        );

        IReadOnlyList<WorkflowStatusResponse> scoped = WorkflowEngineService.ScopeToCurrentChain(
            [primaryWorkflow, failedAuxiliary],
            sinceWorkflowId: null
        );

        Assert.Equal([primaryWorkflow.DatabaseId], scoped.Select(w => w.DatabaseId));
    }

    [Theory]
    [InlineData("op")]
    [InlineData("Process next auxiliary: Task_1 -> Task_2")]
    public void IsAuxiliaryWorkflow_MatchesOnlyTheAuxiliaryRole(string operationId)
    {
        // Identification is by the role the engine reports, not the OperationId naming convention.
        Assert.True(
            WorkflowEngineService.IsAuxiliaryWorkflow(
                CreateWorkflowStatus(
                    createdAt: DateTimeOffset.UtcNow,
                    operationId: operationId,
                    role: WorkflowRole.Auxiliary
                )
            )
        );
        Assert.False(
            WorkflowEngineService.IsAuxiliaryWorkflow(
                CreateWorkflowStatus(
                    createdAt: DateTimeOffset.UtcNow,
                    operationId: operationId,
                    role: WorkflowRole.Primary
                )
            )
        );
    }

    [Fact]
    public void BuildWorkflowFailure_ReportsFailureWhenTheNewestWorkflowIsAbandoned()
    {
        // A wait that ends on an abandoned workflow must never look like success: the abandoned
        // workflow was written off without a superseding workflow, so the action never ran.
        var olderCompleted = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var abandoned = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow, status: PersistentItemStatus.Abandoned);

        WorkflowFailure? failure = WorkflowEngineService.BuildWorkflowFailure([olderCompleted, abandoned]);

        Assert.NotNull(failure);
        Assert.Equal(WorkflowFailureKind.EngineFault, failure.Kind);
        Assert.Equal(abandoned.DatabaseId, failure.WorkflowId);
        Assert.NotNull(failure.LastError);
        Assert.Contains("abandoned", failure.LastError.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildWorkflowFailure_IgnoresAbandonedWorkflowsSupersededByANewerOne()
    {
        // An abandoned workflow with a newer (superseding) workflow on top of it is background
        // noise - the newer workflow's outcome is what counts.
        var abandoned = CreateWorkflowStatus(
            createdAt: DateTimeOffset.UtcNow.AddMinutes(-5),
            status: PersistentItemStatus.Abandoned
        );
        var newerCompleted = CreateWorkflowStatus(createdAt: DateTimeOffset.UtcNow);

        Assert.Null(WorkflowEngineService.BuildWorkflowFailure([abandoned, newerCompleted]));
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenCurrentTaskIsNull_ReturnsIdleWithoutQueryingEngine()
    {
        // Not started / ended: there is nothing transitioning, so the engine must not be queried.
        var instance = new Instance { Id = $"1337/{Guid.NewGuid()}" };
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Idle, result.Status);
        Assert.Null(result.TargetTask);
        Assert.Null(result.Failure);
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadIsActive_ReturnsProcessingFromHeadLabelInSingleCall()
    {
        // A collection head that is Enqueued/Processing/Requeued means the transition is in flight.
        // The target task is read straight from the head's own processNextTargetTask label, so
        // processing resolves in a SINGLE GetCollection call - the collection's workflows must NOT
        // be listed.
        Guid headId = Guid.NewGuid();
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);
        DateTimeOffset engineCurrentTime = DateTimeOffset.UtcNow.AddHours(2);
        DateTimeOffset headCreatedAt = engineCurrentTime.AddSeconds(-42);

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = headId,
                            Status = PersistentItemStatus.Enqueued,
                            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [ProcessNextRequestFactory.ProcessNextTargetTaskLabel] = "Task_2",
                            },
                            StepsCompleted = 4,
                            StepsTotal = 12,
                            CreatedAt = headCreatedAt,
                        },
                    ],
                    CreatedAt = headCreatedAt,
                    CurrentTime = engineCurrentTime,
                }
            );

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Processing, result.Status);
        Assert.Equal("Task_2", result.TargetTask);
        Assert.Null(result.Failure);
        Assert.False(result.Retrying); // Enqueued = first attempt pending, not a retry
        Assert.Equal(new WorkflowStepProgress(Completed: 4, Total: 12), result.Progress);
        Assert.Equal(headCreatedAt, result.StartedAt);
        Assert.Equal(engineCurrentTime, result.CurrentTime);
        var wireStatus = result.ToAppProcessWorkflowStatus();
        Assert.Equal(headCreatedAt, wireStatus.StartedAt);
        Assert.Equal(engineCurrentTime, wireStatus.CurrentTime);
        client.Verify(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()), Times.Once);
        client.VerifyNoOtherCalls(); // ListWorkflows was NOT called for the processing case
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadIsRequeued_ReturnsProcessingWithRetryingFlag()
    {
        // A Requeued head is parked between automatic retry attempts (a previous attempt failed):
        // still Processing to consumers, but flagged Retrying so a waiting UI can explain the
        // longer wait. Resolved from the same single GetCollection call as plain processing.
        Guid headId = Guid.NewGuid();
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);
        DateTimeOffset headCreatedAt = DateTimeOffset.UtcNow.AddHours(-1);
        DateTimeOffset headResumedAt = DateTimeOffset.UtcNow.AddSeconds(-5);
        DateTimeOffset firstFailedAt = DateTimeOffset.UtcNow.AddSeconds(-3);

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = headId,
                            Status = PersistentItemStatus.Requeued,
                            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [ProcessNextRequestFactory.ProcessNextTargetTaskLabel] = "Task_2",
                            },
                            StepsCompleted = 7,
                            StepsTotal = 12,
                            FailedAttempts = 3,
                            FirstFailedAt = firstFailedAt,
                            CreatedAt = headCreatedAt,
                            ResumedAt = headResumedAt,
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
            );

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Processing, result.Status);
        Assert.Equal("Task_2", result.TargetTask);
        Assert.True(result.Retrying);
        Assert.Equal(3, result.FailedAttempts);
        Assert.Equal(firstFailedAt, result.ToAppProcessWorkflowStatus().FirstFailedAt);
        // Resume reruns the head in place: both times pass through unchanged, side by side.
        Assert.Equal(headCreatedAt, result.StartedAt);
        Assert.Equal(headResumedAt, result.ResumedAt);
        Assert.Equal(headResumedAt, result.ToAppProcessWorkflowStatus().ResumedAt);
        Assert.Null(result.Failure);
        Assert.Equal(new WorkflowStepProgress(Completed: 7, Total: 12), result.Progress);
        client.Verify(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()), Times.Once);
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadIsWaiting_ReturnsProcessingWithWaitingReason()
    {
        // A Waiting head is a step that deferred while polling for an external outcome. The work is
        // still in flight, so it must read as Processing (never idle) — but nothing failed, so it is
        // deliberately not flagged Retrying. Its hint is waitingReason: the deferring task's own
        // words, passed through from the collection head to the annotation.
        Guid headId = Guid.NewGuid();
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = headId,
                            Status = PersistentItemStatus.Waiting,
                            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [ProcessNextRequestFactory.ProcessNextTargetTaskLabel] = "Task_2",
                            },
                            StepsCompleted = 4,
                            StepsTotal = 9,
                            WaitingReason = "shipment sent, awaiting delivery receipt",
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
            );

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Processing, result.Status);
        Assert.Equal("Task_2", result.TargetTask);
        Assert.False(result.Retrying);
        Assert.Null(result.Failure);
        Assert.Equal(new WorkflowStepProgress(Completed: 4, Total: 9), result.Progress);
        Assert.Equal("shipment sent, awaiting delivery receipt", result.WaitingReason);
        Assert.Equal("shipment sent, awaiting delivery receipt", result.ToAppProcessWorkflowStatus().WaitingReason);
        client.Verify(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()), Times.Once);
        client.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadIsHeld_ReturnsProcessingWithoutAWaitingReason()
    {
        // A Held head is the whole of what remains of its transition; reading it as settled would report the
        // instance idle while an exchange is open. Not Retrying — nothing failed — and no waiting reason is
        // persisted: the wording is static per task.
        Guid headId = Guid.NewGuid();
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = headId,
                            Status = PersistentItemStatus.Held,
                            Labels = new Dictionary<string, string>(StringComparer.Ordinal)
                            {
                                [ProcessNextRequestFactory.ProcessNextTargetTaskLabel] = "Task_2",
                            },
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
            );

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Processing, result.Status);
        Assert.Equal("Task_2", result.TargetTask);
        Assert.False(result.Retrying);
        Assert.Null(result.Failure);
        Assert.Null(result.WaitingReason);
    }

    [Fact]
    public async Task ResumeAndWaitForWorkflow_ParkedHeldChain_ReleasesEarlyAsCommittedSuccess()
    {
        // A receiver may stay parked for days by design, so the committed chain releases early and the
        // read-path annotation takes over — as for a deferring service task.
        Guid primaryWorkflowId = Guid.NewGuid();
        Guid receiverWorkflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.ResumeWorkflow(Namespace, primaryWorkflowId, It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ResumeWorkflowResponse(primaryWorkflowId, DateTimeOffset.UtcNow, []));
        IReadOnlyList<WorkflowStatusResponse> workflows =
        [
            // Primary workflow explicitly older: ScopeToCurrentChain keeps the anchor by id plus everything created
            // strictly after it, and two UtcNow reads are not guaranteed to differ at one-second granularity.
            CreateWorkflowStatus(
                DateTimeOffset.UtcNow.AddSeconds(-1),
                status: PersistentItemStatus.Completed,
                databaseId: primaryWorkflowId,
                steps:
                [
                    CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                    CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Completed),
                ]
            ),
            CreateWorkflowStatus(
                DateTimeOffset.UtcNow,
                status: PersistentItemStatus.Held,
                databaseId: receiverWorkflowId,
                steps: [CreateStep(ExecuteServiceTask.Key, PersistentItemStatus.Enqueued)]
            ),
        ];
        ServeEventStream(
            client,
            collectionKey,
            () =>
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = primaryWorkflowId,
                            Status = PersistentItemStatus.Completed,
                        },
                        new CollectionHeadStatus
                        {
                            DatabaseId = receiverWorkflowId,
                            Status = PersistentItemStatus.Held,
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
        );
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(workflows);

        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(instance, new StorageVersionMetadata()));

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            instanceClient.Object,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        )
        {
            WorkflowWaitTimeoutMs = 500,
        };

        ProcessNextWorkflowResult result = await service.ResumeAndWaitForWorkflow(
            instance,
            primaryWorkflowId,
            CancellationToken.None
        );

        Assert.Null(result.Failure);
        Assert.True(result.Parked);
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadIsFailed_ReturnsFailedWithFailureDetail()
    {
        // A resume-required head (Failed/Canceled/DependencyFailed) surfaces as Failed with the
        // failure detail built from the collection's workflows.
        Guid headId = Guid.NewGuid();
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);
        WorkflowStatusResponse failedWorkflow = CreateWorkflowStatus(
            createdAt: DateTimeOffset.UtcNow,
            status: PersistentItemStatus.Failed,
            databaseId: headId,
            collectionKey: collectionKey,
            labels: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [ProcessNextRequestFactory.ProcessNextTargetTaskLabel] = "Task_2",
            },
            steps:
            [
                new StepStatusResponse
                {
                    OperationId = "step-op",
                    ProcessingOrder = 0,
                    Command = new StepStatusResponse.CommandDetails { Type = "app" },
                    Status = PersistentItemStatus.Failed,
                    RetryCount = 1,
                    ErrorHistory = [new ErrorEntry(DateTimeOffset.UtcNow, "The service task failed.", 422, false)],
                },
            ]
        );

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    It.IsAny<string?>(),
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([failedWorkflow]);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = headId,
                            Status = PersistentItemStatus.Failed,
                            StepsCompleted = 7,
                            StepsTotal = 12,
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
            );

        var service = new WorkflowEngineService(
            processNextRequestFactory: null!,
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Failed, result.Status);
        Assert.Equal("Task_2", result.TargetTask);
        Assert.NotNull(result.Failure);
        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure.Kind);
        Assert.Equal("The service task failed.", result.Failure.LastError?.Message);
    }

    [Theory]
    [InlineData("Canceled")]
    [InlineData("Failed")]
    public async Task ResolveWorkflowTaskStatus_WhenAcquireDependencyFails_TargetsBlockingWorkflow(string status)
    {
        var instance = CreateInstance(Guid.NewGuid());
        instance.Process.Status = ProcessStatus.Idle;
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        var createdAt = DateTimeOffset.UtcNow;
        var blockingWorkflow = CreateWorkflowStatus(
            createdAt,
            Enum.Parse<PersistentItemStatus>(status),
            collectionKey: collectionKey,
            steps:
            [
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Enqueued),
            ]
        );
        var acquire = CreateWorkflowStatus(
            createdAt.AddSeconds(1),
            PersistentItemStatus.DependencyFailed,
            collectionKey: collectionKey,
            steps: [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Enqueued)]
        );
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateCollection(collectionKey, acquire.DatabaseId, acquire.OverallStatus));
        client
            .Setup(c => c.ListWorkflows(Namespace, collectionKey, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([acquire, blockingWorkflow]);
        var service = CreateService(client, Mock.Of<IInstanceClientWithStorageMetadata>());

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance);

        Assert.Equal(WorkflowActivityStatus.Failed, result.Status);
        Assert.NotNull(result.Failure);
        Assert.Equal(WorkflowFailureKind.EngineFault, result.Failure.Kind);
        Assert.Equal(blockingWorkflow.DatabaseId, result.Failure.RetryTargetWorkflowId ?? result.Failure.WorkflowId);
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_WhenHeadsAreSettled_ReturnsIdleWithSingleCollectionCall()
    {
        // Heads exist but are all terminal-completed: the current task is settled. The common (idle)
        // read must resolve in a SINGLE GetCollection call — the collection's workflows are only
        // listed when a head is actually processing or failed.
        Guid instanceGuid = Guid.NewGuid();
        string collectionKey = instanceGuid.ToString();
        var instance = CreateInstanceOnTask("Task_1", instanceGuid);

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new WorkflowCollectionDetailResponse
                {
                    Key = collectionKey,
                    Namespace = Namespace,
                    Heads =
                    [
                        new CollectionHeadStatus
                        {
                            DatabaseId = Guid.NewGuid(),
                            Status = PersistentItemStatus.Completed,
                            StepsCompleted = 12,
                            StepsTotal = 12,
                        },
                    ],
                    CreatedAt = DateTimeOffset.UtcNow,
                }
            );

        var service = new WorkflowEngineService(
            CreateRequestFactory(),
            client.Object,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance, CancellationToken.None);

        Assert.Equal(WorkflowActivityStatus.Idle, result.Status);
        client.Verify(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()), Times.Once);
        client.VerifyNoOtherCalls(); // crucially, ListWorkflows was NOT called for the settled case
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Completed")]
    [InlineData("Abandoned")]
    public async Task ResolveWorkflowTaskStatus_IdleInAServiceTaskNoWorkflowRuns_ReportsTheTaskAsFailed(
        string? settledHead
    )
    {
        // v8 left an instance whose service task failed idle in the task, with no workflow. Reporting the task as
        // failed shows the frontend's retry, which resumes it.
        PersistentItemStatus? headStatus = settledHead is null ? null : Enum.Parse<PersistentItemStatus>(settledHead);
        Instance instance = CreateServiceTaskInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(headStatus is { } status ? CreateCollection(collectionKey, Guid.NewGuid(), status) : null);
        WorkflowEngineService service = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            serviceTask: new ServiceTaskRunWithoutWorkflow()
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance);

        Assert.Equal(WorkflowActivityStatus.Failed, result.Status);
        Assert.Equal("Task_Service", result.TargetTask);
        Assert.Null(result.Failure);
        Assert.True(result.ServiceTaskWithoutWorkflow);
        AppProcessWorkflowStatus wire = result.ToAppProcessWorkflowStatus();
        Assert.Equal(WorkflowActivityStatus.Failed, wire.Status);
        Assert.Equal("Task_Service", wire.TargetTask);
    }

    [Theory]
    [InlineData(ProcessStatus.Processing, ServiceTaskWithoutWorkflowType)]
    [InlineData(ProcessStatus.Idle, "data")]
    [InlineData(null, "data")]
    public async Task ResolveWorkflowTaskStatus_WithoutAWorkflowOutsideAnIdleServiceTask_ReportsIdle(
        ProcessStatus? processStatus,
        string taskType
    )
    {
        Instance instance = CreateServiceTaskInstance(Guid.NewGuid());
        instance.Process.Status = processStatus;
        instance.Process.CurrentTask.AltinnTaskType = taskType;
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowCollectionDetailResponse?)null);
        WorkflowEngineService service = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            serviceTask: new ServiceTaskRunWithoutWorkflow()
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance);

        Assert.Equal(WorkflowActivityStatus.Idle, result.Status);
        Assert.False(result.ServiceTaskWithoutWorkflow);
    }

    [Fact]
    public async Task ResolveWorkflowTaskStatus_IdleInAServiceTaskWithAFailedWorkflow_ReportsThatWorkflow()
    {
        Instance instance = CreateServiceTaskInstance(Guid.NewGuid());
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        Guid failedId = Guid.NewGuid();
        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c => c.GetCollection(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateCollection(collectionKey, failedId, PersistentItemStatus.Failed));
        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync([
                CreateFailedWorkflow(
                    failedId,
                    ProcessingStatusAcquirer.Key,
                    processingOrder: 0,
                    httpStatusCode: 422,
                    wasRetryable: false
                ),
            ]);
        WorkflowEngineService service = CreateService(
            client,
            Mock.Of<IInstanceClientWithStorageMetadata>(),
            serviceTask: new ServiceTaskRunWithoutWorkflow()
        );

        WorkflowTaskStatus result = await service.ResolveWorkflowTaskStatus(instance);

        Assert.Equal(WorkflowActivityStatus.Failed, result.Status);
        Assert.False(result.ServiceTaskWithoutWorkflow);
        Assert.Equal(failedId, result.Failure?.WorkflowId);
    }

    private const string ServiceTaskWithoutWorkflowType = "service-without-workflow";

    // Idle in its service task, as v8 left it.
    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_CreationWorkflowFails_NamesTheUnfinishedCreation()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Failed),
            ],
            out Guid workflowId
        );

        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_FirstTaskIsAServiceTaskThatFails_TheInstanceIsCreated()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Completed),
                CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Failed),
            ],
            out _
        );

        Assert.Equal(WorkflowFailureKind.StepFailed, result.Failure?.WorkflowFailure.Kind);
        Assert.Null(result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_ReleaseFails_NamesTheUnfinishedCreation()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Completed),
                CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Failed),
                CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Enqueued),
            ],
            out Guid workflowId
        );

        Assert.Equal(ReleaseProcessingStatus.Key, result.Failure?.WorkflowFailure.StepOperationId);
        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_AuxiliaryEnqueueFailsAfterTheRelease_TheInstanceIsCreated()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Completed),
                CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Completed),
                CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Failed),
            ],
            out _
        );

        Assert.Equal(EnqueueAuxiliaryWorkflows.Key, result.Failure?.WorkflowFailure.StepOperationId);
        Assert.Null(result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_AuxiliaryEnqueueFailsBeforeAFirstServiceTask_TheInstanceIsCreated()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Completed),
                CreateStep(EnqueueAuxiliaryWorkflows.Key, PersistentItemStatus.Failed),
                CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Enqueued),
            ],
            out _
        );

        Assert.Equal(EnqueueAuxiliaryWorkflows.Key, result.Failure?.WorkflowFailure.StepOperationId);
        Assert.Null(result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_CreationNotFinishedInTime_TimesOutWithTheStepItReached()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Requeued,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Requeued) with
                {
                    RetryCount = 4,
                    ErrorHistory = [new ErrorEntry(DateTimeOffset.UtcNow, "Register is down.", 503, true)],
                },
                CreateStep(ReleaseProcessingStatus.Key, PersistentItemStatus.Enqueued),
            ],
            out Guid workflowId
        );

        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
        WorkflowFailure failure = Assert.IsType<WorkflowFailure>(result.Failure?.WorkflowFailure);
        Assert.Equal(WorkflowFailureKind.Timeout, failure.Kind);
        Assert.Equal(workflowId, failure.WorkflowId);
        Assert.Equal(CommonTaskInitialization.Key, failure.StepOperationId);
        Assert.Equal(4, failure.RetryCount);
        Assert.Equal("Register is down.", failure.LastError?.Message);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_FirstTaskIsAServiceTaskStillRunning_WaitsOnPastTheCreationDeadline()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Processing,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Completed),
                CreateStep(CommonTaskInitialization.Key, PersistentItemStatus.Completed),
                CreateStep($"{ExecuteServiceTask.Key}: 0", PersistentItemStatus.Processing),
            ],
            out _
        );

        WorkflowFailure failure = Assert.IsType<WorkflowFailure>(result.Failure?.WorkflowFailure);
        Assert.Equal(WorkflowFailureKind.Timeout, failure.Kind);
        Assert.Null(failure.StepOperationId);
        Assert.Null(result.UnfinishedCreationWorkflowId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_StreamFallsSilentBeforeTheInstanceIsCreated_GivesUpTheCreation()
    {
        var time = new FakeTimeProvider();
        DateTimeOffset startedAt = time.GetUtcNow();

        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Processing,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Processing),
            ],
            out Guid workflowId,
            silentStreamOn: time
        );

        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
        Assert.Equal(WorkflowFailureKind.Timeout, result.Failure?.WorkflowFailure.Kind);
        Assert.Equal(CommitProcessState.Key, result.Failure?.WorkflowFailure.StepOperationId);
        Assert.True(time.GetUtcNow() - startedAt < TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_CreationFailsAfterTheLastSnapshot_ReportsTheFailureNotATimeout()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Failed,
            [
                CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed),
                CreateStep(CommitProcessState.Key, PersistentItemStatus.Failed),
            ],
            out Guid workflowId,
            silentStreamOn: new FakeTimeProvider()
        );

        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
        WorkflowFailure failure = Assert.IsType<WorkflowFailure>(result.Failure?.WorkflowFailure);
        Assert.Equal(WorkflowFailureKind.StepFailed, failure.Kind);
        Assert.Equal(CommitProcessState.Key, failure.StepOperationId);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_ReadsFailWhenTheCreationRunsOutOfTime_GivesUpTheCreation()
    {
        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Requeued,
            [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Requeued)],
            out Guid workflowId,
            readsFailWhenTheCreationRunsOutOfTime: true
        );

        Assert.Equal(workflowId, result.UnfinishedCreationWorkflowId);
        WorkflowFailure failure = Assert.IsType<WorkflowFailure>(result.Failure?.WorkflowFailure);
        Assert.Equal(WorkflowFailureKind.Timeout, failure.Kind);
        Assert.Equal(workflowId, failure.WorkflowId);
        Assert.Null(failure.StepOperationId);
        Assert.NotNull(result.Instance);
    }

    [Fact]
    public async Task EnqueueAndWaitForInitialProcessState_AReadFailsBeforeTheCreationRunsOutOfTime_GoesOnWaiting()
    {
        int reads = 0;

        ProcessNextWorkflowResult result = await WaitForInstanceCreation(
            PersistentItemStatus.Completed,
            [CreateStep(ProcessingStatusAcquirer.Key, PersistentItemStatus.Completed)],
            out _,
            instanceReadFails: () => ++reads == 1,
            creationTimeoutMs: 20_000
        );

        Assert.Null(result.Failure);
        Assert.Null(result.UnfinishedCreationWorkflowId);
        Assert.Equal(2, reads);
    }

    /// <summary>
    /// Enqueues the workflow that creates an instance and waits for it, with the engine reporting the workflow in
    /// <paramref name="status"/> with <paramref name="steps"/>. The instance has
    /// <paramref name="creationTimeoutMs"/> to be created and the wait lasts 700 ms longer, unless
    /// <paramref name="silentStreamOn"/> gives a clock: the event stream then sends nothing and the wait keeps its
    /// default times.
    /// </summary>
    private static Task<ProcessNextWorkflowResult> WaitForInstanceCreation(
        PersistentItemStatus status,
        IReadOnlyList<StepStatusResponse> steps,
        out Guid workflowId,
        bool readsFailWhenTheCreationRunsOutOfTime = false,
        FakeTimeProvider? silentStreamOn = null,
        Func<bool>? instanceReadFails = null,
        int creationTimeoutMs = 300
    )
    {
        Guid creationWorkflowId = workflowId = Guid.NewGuid();
        var instance = CreateInstance(Guid.NewGuid());
        var versions = new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 2);
        string collectionKey = new InstanceIdentifier(instance).InstanceGuid.ToString();
        FakeTimeProvider time = silentStreamOn ?? new FakeTimeProvider();
        DateTimeOffset creationDeadline = time.GetUtcNow().AddMilliseconds(creationTimeoutMs);
        bool ReadFails() => readsFailWhenTheCreationRunsOutOfTime && time.GetUtcNow() >= creationDeadline;

        var client = new Mock<IWorkflowEngineClient>(MockBehavior.Strict);
        client
            .Setup(c =>
                c.EnqueueWorkflows(
                    Namespace,
                    It.IsAny<string>(),
                    collectionKey,
                    It.IsAny<WorkflowEnqueueRequest>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(
                new WorkflowEnqueueResponse.Accepted
                {
                    Workflows = [new WorkflowResult { DatabaseId = creationWorkflowId, Namespace = Namespace }],
                }
            );
        if (silentStreamOn is null)
        {
            ServeEventStream(
                client,
                collectionKey,
                () => CreateCollection(collectionKey, creationWorkflowId, status),
                time
            );
        }
        else
        {
            client
                .Setup(c => c.StreamCollectionEvents(Namespace, collectionKey, It.IsAny<CancellationToken>()))
                .Returns((string _, string _, CancellationToken cancellationToken) => Silence(cancellationToken));
        }

        client
            .Setup(c =>
                c.ListWorkflows(
                    Namespace,
                    collectionKey,
                    It.IsAny<Dictionary<string, string>?>(),
                    It.IsAny<IReadOnlyList<PersistentItemStatus>?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                ReadFails()
                    ? throw new HttpRequestException("Bad gateway", null, HttpStatusCode.BadGateway)
                    :
                    [
                        CreateWorkflowStatus(
                            DateTimeOffset.UtcNow,
                            status,
                            databaseId: creationWorkflowId,
                            steps: [.. steps.Select((step, index) => step with { ProcessingOrder = index })]
                        ),
                    ]
            );
        var instanceClient = new Mock<IInstanceClientWithStorageMetadata>(MockBehavior.Strict);
        instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    instance,
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(() =>
                ReadFails() || instanceReadFails?.Invoke() == true
                    ? throw new HttpRequestException("Bad gateway", null, HttpStatusCode.BadGateway)
                    : new InstanceWithStorageMetadata(instance, versions)
            );

        var service = CreateService(client, instanceClient.Object, timeProvider: time);
        if (silentStreamOn is null)
        {
            service.InstanceCreationTimeoutMs = creationTimeoutMs;
            service.WorkflowWaitTimeoutMs = creationTimeoutMs + 700;
        }

        return RunOnFakeClock(
            time,
            () =>
                service.EnqueueAndWaitForInitialProcessState(
                    instance,
                    versions,
                    CreateProcessStateChange(instance),
                    isInstantiation: true
                )
        );

        async IAsyncEnumerable<WorkflowCollectionDetailResponse> Silence(
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, time, cancellationToken);
            yield break;
        }
    }

    private static Instance CreateServiceTaskInstance(Guid instanceGuid)
    {
        Instance instance = CreateInstance(instanceGuid);
        instance.Process.CurrentTask = new ProcessElementInfo
        {
            ElementId = "Task_Service",
            AltinnTaskType = ServiceTaskWithoutWorkflowType,
            Flow = 3,
        };
        return instance;
    }

    private sealed class ServiceTaskRunWithoutWorkflow : IServiceTask
    {
        public string Type => ServiceTaskWithoutWorkflowType;

        public void DefineExecute(PipelineBuilder.ServiceTask pipeline) =>
            pipeline.Stage(_ => Task.FromResult(ServiceTaskResult.Completed()));
    }

    private static Instance CreateInstanceOnTask(string elementId, Guid? instanceGuid = null) =>
        new()
        {
            Id = $"1337/{instanceGuid ?? Guid.NewGuid()}",
            Process = new ProcessState
            {
                CurrentTask = new ProcessElementInfo { ElementId = elementId, Flow = 0 },
            },
        };

    private static WorkflowCollectionDetailResponse CreateCollection(
        string collectionKey,
        Guid headId,
        PersistentItemStatus headStatus
    ) =>
        new()
        {
            Key = collectionKey,
            Namespace = Namespace,
            Heads = [new CollectionHeadStatus { DatabaseId = headId, Status = headStatus }],
            CreatedAt = DateTimeOffset.UtcNow,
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

    private static WorkflowStatusResponse CreateWorkflowStatus(
        DateTimeOffset createdAt,
        PersistentItemStatus status = PersistentItemStatus.Completed,
        string operationId = "op",
        WorkflowRole role = WorkflowRole.Primary,
        Guid? databaseId = null,
        string? collectionKey = null,
        Dictionary<string, string>? labels = null,
        IReadOnlyList<StepStatusResponse>? steps = null
    ) =>
        new()
        {
            DatabaseId = databaseId ?? Guid.NewGuid(),
            OperationId = operationId,
            IdempotencyKey = Guid.NewGuid().ToString(),
            Namespace = Namespace,
            CollectionKey = collectionKey,
            CreatedAt = createdAt,
            OverallStatus = status,
            Role = role,
            Labels = labels,
            Steps = steps ?? [],
        };

    private static WorkflowStatusResponse CreateFailedWorkflow(
        Guid workflowId,
        string failedOperationId,
        int processingOrder,
        int? httpStatusCode,
        bool wasRetryable,
        bool precedingCompletedAcquire = false
    )
    {
        var steps = new List<StepStatusResponse>();
        if (precedingCompletedAcquire)
        {
            steps.Add(
                new StepStatusResponse
                {
                    DatabaseId = Guid.NewGuid(),
                    OperationId = ProcessingStatusAcquirer.Key,
                    ProcessingOrder = 0,
                    Command = new StepStatusResponse.CommandDetails { Type = "app" },
                    Status = PersistentItemStatus.Completed,
                    RetryCount = 0,
                }
            );
        }

        steps.Add(
            new StepStatusResponse
            {
                DatabaseId = Guid.NewGuid(),
                OperationId = failedOperationId,
                ProcessingOrder = processingOrder,
                Command = new StepStatusResponse.CommandDetails { Type = "app" },
                Status = PersistentItemStatus.Failed,
                RetryCount = 0,
                ErrorHistory =
                [
                    new ErrorEntry(DateTimeOffset.UtcNow, "Workflow callback failed.", httpStatusCode, wasRetryable),
                ],
            }
        );

        return new WorkflowStatusResponse
        {
            DatabaseId = workflowId,
            OperationId = "Process next",
            IdempotencyKey = "process-next-key",
            Namespace = Namespace,
            CollectionKey = Guid.NewGuid().ToString(),
            CreatedAt = DateTimeOffset.UtcNow,
            OverallStatus = PersistentItemStatus.Failed,
            Role = WorkflowRole.Primary,
            Steps = steps,
        };
    }

    /// <summary>
    /// Serves the collection's event stream: a snapshot of <paramref name="heads"/> at once and another every sweep,
    /// until the wait hangs up.
    /// </summary>
    private static void ServeEventStream(
        Mock<IWorkflowEngineClient> client,
        string collectionKey,
        Func<WorkflowCollectionDetailResponse> heads,
        TimeProvider? timeProvider = null
    )
    {
        client
            .Setup(c => c.StreamCollectionEvents(Namespace, collectionKey, It.IsAny<CancellationToken>()))
            .Returns((string _, string _, CancellationToken cancellationToken) => Snapshots(cancellationToken));

        async IAsyncEnumerable<WorkflowCollectionDetailResponse> Snapshots(
            [EnumeratorCancellation] CancellationToken cancellationToken
        )
        {
            while (true)
            {
                yield return heads();
                await Task.Delay(TimeSpan.FromSeconds(5), timeProvider ?? TimeProvider.System, cancellationToken);
            }
        }
    }

    private static WorkflowEngineService CreateService(
        Mock<IWorkflowEngineClient> client,
        IInstanceClientWithStorageMetadata instanceClient,
        Authenticated? authentication = null,
        TimeProvider? timeProvider = null,
        IServiceTask? serviceTask = null,
        WorkflowDataEncryptor? encryptor = null
    ) =>
        new(
            CreateRequestFactory(authentication, serviceTask, encryptor),
            client.Object,
            instanceClient,
            new AppIdentifier(Org, App),
            NullLogger<WorkflowEngineService>.Instance,
            timeProvider ?? TimeProvider.System
        );

    /// <summary>
    /// Runs <paramref name="wait"/> on the calling thread alone, and moves <paramref name="clock"/> on by 10 ms
    /// whenever the wait has nothing left to run. Its timers then fire in order, however busy the test runner is.
    /// That holds only while the code under test resumes on the captured context: after
    /// <c>ConfigureAwait(false)</c> or a hop to the thread pool the clock runs ahead of the wait, and the tests that
    /// assert on delays fail.
    /// </summary>
    private static Task<TResult> RunOnFakeClock<TResult>(FakeTimeProvider clock, Func<Task<TResult>> wait)
    {
        SynchronizationContext? previous = SynchronizationContext.Current;
        var thisThread = new SingleThreadContext();
        SynchronizationContext.SetSynchronizationContext(thisThread);
        try
        {
            DateTimeOffset startedAt = clock.GetUtcNow();
            Task<TResult> waiting = wait();
            while (!waiting.IsCompleted)
            {
                if (thisThread.RunNext())
                {
                    continue;
                }

                if (clock.GetUtcNow() - startedAt > TimeSpan.FromHours(1))
                {
                    throw new TimeoutException("The wait did not end within an hour on the fake clock.");
                }

                clock.Advance(TimeSpan.FromMilliseconds(10));
            }

            return waiting;
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private sealed class SingleThreadContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posted = new();

        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue((d, state));

        public bool RunNext()
        {
            if (!_posted.TryDequeue(out var work))
            {
                return false;
            }

            work.Callback(work.State);
            return true;
        }
    }

    private static ProcessNextRequestFactory CreateRequestFactory(
        Authenticated? currentAuthentication = null,
        IServiceTask? serviceTask = null,
        WorkflowDataEncryptor? encryptor = null
    )
    {
        var services = new ServiceCollection();
        services.AddSingleton<AppImplementationFactory>();
        if (serviceTask is not null)
        {
            services.AddSingleton(serviceTask);
        }
        ServiceProvider serviceProvider = services.BuildServiceProvider();
        var authentication = new Mock<IAuthenticationContext>(MockBehavior.Strict);
        authentication
            .SetupGet(context => context.Current)
            .Returns(currentAuthentication ?? TestAuthentication.GetUserAuthentication());
        var callbackTokenGenerator = new Mock<IWorkflowCallbackTokenGenerator>(MockBehavior.Strict);
        callbackTokenGenerator
            .Setup(generator =>
                generator.GenerateToken(It.IsAny<Guid>(), It.IsAny<Actor>(), It.IsAny<IEnumerable<WorkflowRequest>>())
            )
            .Returns(
                (Guid _, Actor actor, IEnumerable<WorkflowRequest> _) => WorkflowCallbackActorClaim.Serialize(actor)
            );
        AppImplementationFactory appImplementationFactory =
            serviceProvider.GetRequiredService<AppImplementationFactory>();
        return new ProcessNextRequestFactory(
            appImplementationFactory,
            authentication.Object,
            new AppIdentifier(Org, App),
            Options.Create(new AppSettings()),
            callbackTokenGenerator.Object,
            new ProcessStepOptionsResolver([]),
            encryptor ?? TestWorkflowDataEncryptor.Create(),
            Mock.Of<IAppMetadata>(metadata => metadata.ApplicationMetadata == new ApplicationMetadata(Namespace))
        );
    }

    /// <summary>The actor in the request's callback token, which these tests mint as the actor's JSON.</summary>
    private static Actor TokenActor(WorkflowEnqueueRequest request) =>
        WorkflowCallbackActorClaim.Deserialize(request.Context!.Value.GetProperty("callbackToken").GetString())!;

    private static Instance CreateInstance(Guid instanceGuid) =>
        new()
        {
            Id = $"1337/{instanceGuid}",
            AppId = Namespace,
            Org = Org,
            InstanceOwner = new InstanceOwner { PartyId = "1337" },
            Process = new ProcessState
            {
                StartEvent = "StartEvent_1",
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = "Task_1",
                    AltinnTaskType = "data",
                    Flow = 2,
                },
            },
            Data = [],
        };

    private static ProcessStateChange CreateProcessStateChange(Instance instance) =>
        new()
        {
            OldProcessState = instance.Process,
            NewProcessState = new ProcessState
            {
                StartEvent = instance.Process?.StartEvent,
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = "Task_2",
                    AltinnTaskType = "confirmation",
                    Flow = 3,
                },
            },
            Events = [],
        };
}
