using System.Globalization;
using System.Security.Claims;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;
using static LocalTest.Tests.Storage.InstanceMutationsControllerFactory;

namespace LocalTest.Tests.Storage;

public sealed class InstanceMutationsControllerWorkflowDeleteTests
{
    private readonly Mock<IAuthorizationService> _policies = new(MockBehavior.Strict);

    public InstanceMutationsControllerWorkflowDeleteTests()
    {
        foreach (
            string policy in new[]
            {
                AuthzConstants.POLICY_INSTANCE_DELETE,
                AuthzConstants.POLICY_INSTANCE_COMPLETE,
            }
        )
        {
            _policies
                .Setup(service => service.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), null, policy))
                .ReturnsAsync(AuthorizationResult.Success());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HardDeleteWhileProcessing_ReplaysUntilConfirmation_ThenReleasesTheInstance(
        bool deleteDataElement
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Guid dataElementId = Guid.NewGuid();
        if (deleteDataElement)
        {
            await storage.DataRepository.Create(
                new DataElement
                {
                    Id = dataElementId.ToString(),
                    InstanceGuid = InstanceGuid(instance).ToString(),
                    DataType = "model",
                    LastChanged = DateTime.UtcNow,
                }
            );
        }

        instance = await SetProcessing(storage, instance, ended: true);
        var headers = await WorkflowHeaders(storage, instance);
        InstanceMutationRequest delete = new()
        {
            ExpectedProcessStatus = ProcessStatus.Processing,
            DeleteInstance = new() { Hard = true },
            DeleteDataElements = deleteDataElement
                ? [new() { DataElementId = dataElementId }]
                : null,
            CallerResult = "deleted",
        };

        var deleted = Answer(await Save(storage, instance, delete, headers));
        Assert.False(deleted.Replayed);
        Assert.True(deleted.Instance.Status.IsHardDeleted);
        Assert.Equal(ProcessStatus.Processing, deleted.Instance.Process.Status);
        Assert.Empty(deleted.Instance.Data);

        var replay = Answer(await Save(storage, instance, delete, headers));
        Assert.True(replay.Replayed);
        Assert.Equal(delete.CallerResult, replay.CallerResult);
        Assert.Equal(deleted.Instance.Status.HardDeleted, replay.Instance.Status.HardDeleted);

        var confirmed = Answer(
            await Save(
                storage,
                instance,
                new()
                {
                    ExpectedProcessStatus = ProcessStatus.Processing,
                    AddCompleteConfirmation = true,
                },
                await WorkflowHeaders(storage, instance)
            )
        );
        Assert.Equal(AppOrg, Assert.Single(confirmed.Instance.CompleteConfirmations).StakeholderId);
        Assert.Equal(ProcessStatus.Processing, confirmed.Instance.Process.Status);

        var stale = await Save(storage, instance, delete, headers);
        Assert.Equal(
            StatusCodes.Status412PreconditionFailed,
            Assert.IsType<ObjectResult>(stale).StatusCode
        );

        instance.Process.Status = ProcessStatus.Idle;
        var released = Answer(
            await Save(
                storage,
                instance,
                new()
                {
                    ExpectedProcessStatus = ProcessStatus.Processing,
                    ProcessState = new() { State = instance.Process },
                },
                await WorkflowHeaders(storage, instance)
            )
        );
        Assert.Equal(ProcessStatus.Idle, released.Instance.Process.Status);
        Assert.True(released.Instance.Status.IsHardDeleted);
        Assert.Single(released.Instance.CompleteConfirmations);
        _policies.Verify(
            service =>
                service.AuthorizeAsync(
                    It.IsAny<ClaimsPrincipal>(),
                    null,
                    AuthzConstants.POLICY_INSTANCE_DELETE
                ),
            Times.Once
        );
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task WorkflowDeleteBeforeRelease_RequiresEndedProcessWithoutCurrentTask(
        bool ended,
        bool hasCurrentTask
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        instance = await SetProcessing(storage, instance, ended, hasCurrentTask);

        var result = await Save(
            storage,
            instance,
            new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                DeleteInstance = new() { Hard = true },
            },
            await WorkflowHeaders(storage, instance)
        );

        ObjectResult conflict = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, conflict.StatusCode);
        Assert.Equal("process_not_ended", Assert.IsType<ProblemDetails>(conflict.Value).Type);
    }

    [Fact]
    public async Task WorkflowDelete_CanStillEndAndReleaseTheProcessInTheSameSave()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        instance = await SetProcessing(storage, instance, ended: false);

        var result = await Save(
            storage,
            instance,
            new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                DeleteInstance = new() { Hard = true },
                ProcessState = new()
                {
                    State = new ProcessState
                    {
                        Status = ProcessStatus.Idle,
                        Ended = DateTime.UtcNow,
                        EndEvent = "EndEvent_1",
                    },
                },
            },
            await WorkflowHeaders(storage, instance)
        );

        Instance released = Answer(result).Instance;
        Assert.True(released.Status.IsHardDeleted);
        Assert.Equal(ProcessStatus.Idle, released.Process.Status);
    }

    [Theory]
    [InlineData(StorageHeaders.IfInstanceVersionMatch)]
    [InlineData(StorageHeaders.IfProcessStateVersionMatch)]
    [InlineData(StorageHeaders.IdempotencyKey)]
    public async Task WorkflowDeleteBeforeRelease_RequiresWorkflowHeaders(string missingHeader)
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        var headers = await WorkflowHeaders(storage, instance);
        headers.Remove(missingHeader);

        var result = await Save(
            storage,
            instance,
            new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                DeleteInstance = new() { Hard = true },
            },
            headers
        );

        Assert.IsType<BadRequestObjectResult>(result);
    }

    [Fact]
    public async Task HardDeleteOutsideAWorkflow_DoesNotRequireAnEndedProcess()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        instance.Process = new ProcessState
        {
            Status = ProcessStatus.Idle,
            CurrentTask = new ProcessElementInfo { ElementId = "Task_1" },
        };
        instance = await storage.InstanceRepository.Update(
            instance,
            [nameof(Instance.Process)],
            CancellationToken.None
        );

        var result = await Save(
            storage,
            instance,
            new() { DeleteInstance = new() { Hard = true } },
            []
        );

        Assert.True(Answer(result).Instance.Status.IsHardDeleted);
    }

    [Theory]
    [InlineData("workflow delete with process events")]
    [InlineData("workflow delete with a complete confirmation")]
    [InlineData("workflow delete with a process state that does not end the process")]
    [InlineData("release and delete without an end event")]
    [InlineData("release and delete that leaves the instance processing")]
    [InlineData("delete outside a workflow with data element deletes")]
    [InlineData("delete outside a workflow with process events")]
    [InlineData("delete outside a workflow with a process state")]
    public async Task DeleteInstance_WhenShapeIsInvalid_ReturnsBadRequest(string shape)
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        InstanceEvent[] endEvent =
        [
            new InstanceEvent
            {
                EventType = "process_EndEvent",
                User = new PlatformUser { OrgId = AppOrg },
            },
        ];
        InstanceMutationRequest request = shape switch
        {
            "workflow delete with process events" => new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new() { Events = [.. endEvent] },
            },
            "workflow delete with a complete confirmation" => new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                AddCompleteConfirmation = true,
            },
            "workflow delete with a process state that does not end the process" => new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new() { State = new ProcessState { Started = DateTime.UtcNow } },
            },
            "release and delete without an end event" => new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new()
                {
                    State = new ProcessState
                    {
                        Status = ProcessStatus.Idle,
                        Ended = DateTime.UtcNow,
                    },
                },
            },
            "release and delete that leaves the instance processing" => new()
            {
                ExpectedProcessStatus = ProcessStatus.Processing,
                ProcessState = new()
                {
                    State = new ProcessState
                    {
                        Status = ProcessStatus.Processing,
                        Ended = DateTime.UtcNow,
                        EndEvent = "EndEvent_1",
                    },
                },
            },
            "delete outside a workflow with data element deletes" => new()
            {
                DeleteDataElements = [new() { DataElementId = Guid.NewGuid() }],
            },
            "delete outside a workflow with process events" => new()
            {
                ProcessState = new() { Events = [.. endEvent] },
            },
            "delete outside a workflow with a process state" => new()
            {
                ProcessState = new() { State = new ProcessState { Started = DateTime.UtcNow } },
            },
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };
        request.DeleteInstance = new() { Hard = true };

        var result = await Save(
            storage,
            instance,
            request,
            await WorkflowHeaders(storage, instance)
        );

        Assert.Equal(
            "deleteInstance cannot be combined with other aggregate mutation operations.",
            Assert.IsType<BadRequestObjectResult>(result).Value
        );
    }

    private static Task<Instance> SetProcessing(
        LocalStorageFixture storage,
        Instance instance,
        bool ended,
        bool hasCurrentTask = false
    )
    {
        instance.Process = new ProcessState
        {
            Status = ProcessStatus.Processing,
            Ended = ended ? DateTime.UtcNow : null,
            CurrentTask = hasCurrentTask ? new ProcessElementInfo { ElementId = "Task_1" } : null,
        };
        return storage.InstanceRepository.Update(
            instance,
            [nameof(Instance.Process)],
            CancellationToken.None
        );
    }

    private static async Task<Dictionary<string, string>> WorkflowHeaders(
        LocalStorageFixture storage,
        Instance instance
    )
    {
        var versions = await ReadVersions(storage, instance);
        return new()
        {
            [StorageHeaders.IdempotencyKey] = Guid.NewGuid().ToString(),
            [StorageHeaders.IfInstanceVersionMatch] = versions.InstanceVersion.ToString(
                CultureInfo.InvariantCulture
            ),
            [StorageHeaders.IfProcessStateVersionMatch] = versions.ProcessStateVersion.ToString(
                CultureInfo.InvariantCulture
            ),
        };
    }

    private async Task<ActionResult> Save(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequest request,
        Dictionary<string, string> headers
    )
    {
        var controller = CreateController(
            storage,
            new Mock<IAuthorization>(MockBehavior.Strict).Object,
            request,
            headers,
            org: AppOrg,
            policyAuthorizationService: _policies.Object,
            application: new Application
            {
                Id = instance.AppId,
                Org = AppOrg,
                DataTypes =
                [
                    new DataType
                    {
                        Id = "model",
                        TaskIds = ["Task_1"],
                        AppLogic = new ApplicationLogic { AutoDeleteOnProcessEnd = true },
                    },
                ],
            }
        );
        return (
            await controller.CommitMutation(501337, InstanceGuid(instance), CancellationToken.None)
        ).Result!;
    }

    private static InstanceMutationResponse Answer(ActionResult result) =>
        Assert.IsType<InstanceMutationResponse>(Assert.IsType<OkObjectResult>(result).Value);
}
