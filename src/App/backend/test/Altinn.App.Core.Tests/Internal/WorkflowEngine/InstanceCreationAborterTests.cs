using System.Net;
using System.Security.Claims;
using Altinn.App.Core.Features;
using Altinn.App.Core.Helpers;
using Altinn.App.Core.Internal.Auth;
using Altinn.App.Core.Internal.Data;
using Altinn.App.Core.Internal.Instances;
using Altinn.App.Core.Internal.Storage;
using Altinn.App.Core.Internal.WorkflowEngine;
using Altinn.App.Core.Internal.WorkflowEngine.Http;
using Altinn.App.Core.Internal.WorkflowEngine.Models.Engine;
using Altinn.App.Core.Models;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Altinn.App.Core.Tests.Internal.WorkflowEngine;

public class InstanceCreationAborterTests
{
    private const string Org = "ttd";
    private const string App = "test-app";
    private const string Namespace = $"{Org}/{App}";
    private const int InstanceOwnerPartyId = 1337;

    private static readonly ClaimsPrincipal _caller = new(new ClaimsIdentity("test"));
    private static readonly StorageVersionMetadata _versionsAtEnqueue = new(InstanceVersion: 2, ProcessStateVersion: 1);

    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _instanceGuid = Guid.NewGuid();
    private readonly Mock<IWorkflowEngineClient> _engine = new(MockBehavior.Strict);
    private readonly Mock<IInstanceClientWithStorageMetadata> _instanceClient = new(MockBehavior.Strict);
    private readonly Mock<IInstanceMutationClient> _mutationClient = new(MockBehavior.Strict);
    private readonly Mock<IAuthorizationService> _authorization = new(MockBehavior.Strict);
    private readonly List<string> _calls = [];
    private readonly List<Write> _writes = [];
    private bool _callerMayWrite = true;
    private bool _callerMayDelete = true;
    private Exception? _releaseFailure;
    private Exception? _deleteFailure;

    public InstanceCreationAborterTests()
    {
        SetupAuthorization("write", () => _callerMayWrite);
        SetupAuthorization("delete", () => _callerMayDelete);
        SetupStorageWrites();
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .Callback(() => _calls.Add("abandon"))
            .ReturnsAsync(new AbandonWorkflowResponse(_workflowId, DateTimeOffset.UtcNow));
    }

    [Fact]
    public async Task Abort_InstanceHeldByTheFailedWorkflow_ReleasesItAsServiceOwnerThenDeletesItAsTheCaller()
    {
        using var telemetry = new TelemetrySink();
        SetupStoredInstance(
            ProcessStatus.Processing,
            new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3)
        );

        InstanceCreationAbortOutcome outcome = await CreateAborter(telemetry.Object)
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, outcome);
        Assert.Equal(["release", "delete", "abandon"], _calls);
        Write release = _writes[0];
        Assert.Equal(StorageAuthenticationMethod.ServiceOwner(), release.Authentication);
        Assert.Equal(ProcessStatus.Processing, release.Mutation.ExpectedProcessStatus);
        Assert.Equal(ProcessStatus.Idle, release.Mutation.ProcessState?.State?.Status);
        Assert.Equal("StartEvent_1", release.Mutation.ProcessState?.State?.StartEvent);
        Assert.Equal((7, 3), (release.Preconditions?.InstanceVersion, release.Preconditions?.ProcessStateVersion));
        Write delete = _writes[1];
        Assert.Null(delete.Authentication);
        Assert.True(delete.Mutation.DeleteInstance?.Hard);
        Assert.Equal(ProcessStatus.Idle, delete.Mutation.ExpectedProcessStatus);
        Assert.Equal((8, 4), (delete.Preconditions?.InstanceVersion, delete.Preconditions?.ProcessStateVersion));
        Assert.Equal(1, DeletionsCounted(telemetry));
    }

    [Fact]
    public async Task Abort_InstanceTheWorkflowNeverClaimed_DeletesItAtTheVersionsItWasEnqueuedWith()
    {
        SetupStoredInstance(ProcessStatus.Idle, _versionsAtEnqueue);

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, outcome);
        Assert.Equal(["delete", "abandon"], _calls);
        Write delete = Assert.Single(_writes);
        Assert.Equal((2, 1), (delete.Preconditions?.InstanceVersion, delete.Preconditions?.ProcessStateVersion));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Abort_CallerMayNotWriteOrDelete_LeavesTheInstanceAlone(bool mayWrite, bool mayDelete)
    {
        _callerMayWrite = mayWrite;
        _callerMayDelete = mayDelete;

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, outcome);
        Assert.Empty(_calls);
    }

    [Fact]
    public async Task Abort_InstanceCannotBeRead_LeavesItAlone()
    {
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ThrowsAsync(new HttpRequestException("Storage is down"));

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, outcome);
        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Abort_ReleaseFails_LeavesTheInstanceAsItWas(HttpStatusCode status)
    {
        SetupStoredInstance(
            ProcessStatus.Processing,
            new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3)
        );
        _releaseFailure = new PlatformHttpException(status, "refused");

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, outcome);
        Assert.Equal(["release"], _calls);
    }

    [Fact]
    public async Task Abort_DeleteFailsAfterTheRelease_ReportsTheInstanceAsReleasedAndKeepsTheWorkflow()
    {
        using var telemetry = new TelemetrySink();
        SetupStoredInstance(
            ProcessStatus.Processing,
            new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3)
        );
        _deleteFailure = new PlatformHttpException(HttpStatusCode.Forbidden, "forbidden");

        InstanceCreationAbortOutcome outcome = await CreateAborter(telemetry.Object)
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.ReleasedButNotDeleted, outcome);
        Assert.Equal(["release", "delete"], _calls);
        Assert.Equal(0, DeletionsCounted(telemetry));
    }

    [Fact]
    public async Task Abort_SomeoneWroteToTheUnclaimedInstance_LeavesItAsItWas()
    {
        SetupStoredInstance(ProcessStatus.Idle, new StorageVersionMetadata(InstanceVersion: 3, ProcessStateVersion: 1));
        _deleteFailure = new PlatformHttpException(HttpStatusCode.PreconditionFailed, "version mismatch");

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.NotDeleted, outcome);
        Assert.Equal(["delete"], _calls);
    }

    [Fact]
    public async Task Abort_EngineRefusesTheAbandon_StillReportsTheInstanceAsDeleted()
    {
        SetupStoredInstance(
            ProcessStatus.Processing,
            new StorageVersionMetadata(InstanceVersion: 7, ProcessStateVersion: 3)
        );
        _engine
            .Setup(c => c.AbandonWorkflow(Namespace, _workflowId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("conflict", null, HttpStatusCode.Conflict));

        InstanceCreationAbortOutcome outcome = await CreateAborter()
            .Abort(CreateInstance(), _versionsAtEnqueue, _workflowId, default);

        Assert.Equal(InstanceCreationAbortOutcome.Deleted, outcome);
    }

    private sealed record Write(
        StorageInstanceMutationRequest Mutation,
        StorageAuthenticationMethod? Authentication,
        StorageWritePreconditions? Preconditions
    );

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

    private void SetupStoredInstance(ProcessStatus processStatus, StorageVersionMetadata versions) =>
        _instanceClient
            .Setup(c =>
                c.GetInstanceWithStorageMetadata(
                    It.IsAny<Instance>(),
                    It.IsAny<StorageAuthenticationMethod?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(new InstanceWithStorageMetadata(CreateInstance(processStatus), versions));

    /// <summary>
    /// Storage takes a release and a delete, unless told to fail them. A release raises both versions by one.
    /// </summary>
    private void SetupStorageWrites() =>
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
                    bool isDelete = mutation.DeleteInstance is not null;
                    _calls.Add(isDelete ? "delete" : "release");
                    _writes.Add(new Write(mutation, authentication, preconditions));
                    if ((isDelete ? _deleteFailure : _releaseFailure) is { } failure)
                    {
                        throw failure;
                    }

                    return Task.FromResult(
                        new InstanceMutationWithStorageMetadata(
                            CreateInstance(ProcessStatus.Idle),
                            new StorageVersionMetadata(
                                preconditions?.InstanceVersion + 1,
                                preconditions?.ProcessStateVersion + 1
                            )
                        )
                    );
                }
            );

    private void SetupAuthorization(string action, Func<bool> allowed) =>
        _authorization
            .Setup(a =>
                a.AuthorizeAction(
                    new AppIdentifier(Org, App),
                    It.IsAny<InstanceIdentifier>(),
                    _caller,
                    action,
                    It.IsAny<string?>(),
                    It.IsAny<CancellationToken>()
                )
            )
            .ReturnsAsync(allowed);

    private static double DeletionsCounted(TelemetrySink telemetry) =>
        telemetry
            .CapturedMetrics.Where(metric => metric.Key.Name == Telemetry.Instances.MetricNameInstancesDeleted)
            .SelectMany(metric => metric.Value)
            .Sum(measurement => measurement.Value);

    private InstanceCreationAborter CreateAborter(Telemetry? telemetry = null) =>
        new(
            _engine.Object,
            _instanceClient.Object,
            _mutationClient.Object,
            _authorization.Object,
            new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = _caller } },
            new AppIdentifier(Org, App),
            NullLogger<InstanceCreationAborter>.Instance,
            telemetry
        );
}
