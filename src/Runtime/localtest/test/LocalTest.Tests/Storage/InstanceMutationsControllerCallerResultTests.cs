using System.Globalization;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Controllers;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;
using static LocalTest.Tests.Storage.InstanceMutationsControllerFactory;

namespace LocalTest.Tests.Storage;

public sealed class InstanceMutationsControllerCallerResultTests
{
    private const string CallerResult = """{"kind":"success","action":"confirm"}""";

    public static TheoryData<string, bool, string> InvalidCallerResults =>
        new()
        {
            { CallerResult, false, "callerResult requires Idempotency-Key." },
            { "", true, "callerResult must be 1 to 4096 characters long." },
            { new string('x', 4097), true, "callerResult must be 1 to 4096 characters long." },
            { "{\"kind\":\0}", true, "callerResult must not contain a NUL character." },
        };

    [Theory]
    [MemberData(nameof(InvalidCallerResults))]
    public async Task CommitMutation_InvalidCallerResult_ReturnsBadRequest(
        string callerResult,
        bool withIdempotencyKey,
        string expectedDetail
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest { CallerResult = callerResult },
            withIdempotencyKey ? await IdempotencyHeaders(storage, instance, Guid.NewGuid()) : []
        );

        ObjectResult badRequest = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
        Assert.Equal(expectedDetail, Assert.IsType<ProblemDetails>(badRequest.Value).Detail);
    }

    [Fact]
    public async Task CommitMutation_InvalidCallerResult_IsRefusedBeforeTheInstanceIsRead()
    {
        await using LocalStorageFixture storage = new();
        Instance missing = new() { Id = $"501337/{Guid.NewGuid()}" };

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            missing,
            new InstanceMutationRequest { CallerResult = "" },
            new()
            {
                [StorageHeaders.IdempotencyKey] = Guid.NewGuid().ToString(),
                [StorageHeaders.IfInstanceVersionMatch] = "1",
            }
        );

        ObjectResult badRequest = Assert.IsType<ObjectResult>(result.Result);
        Assert.Equal(StatusCodes.Status400BadRequest, badRequest.StatusCode);
        Assert.Equal(
            "callerResult must be 1 to 4096 characters long.",
            Assert.IsType<ProblemDetails>(badRequest.Value).Detail
        );
    }

    [Fact]
    public async Task CommitMutation_CallerResultOf4096Characters_IsAccepted()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest { CallerResult = new string('x', 4096) },
            await IdempotencyHeaders(storage, instance, Guid.NewGuid())
        );

        Assert.IsType<OkObjectResult>(result.Result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("skd")]
    public async Task CommitMutation_CallerResultFromAnyoneButTheInstancesOwnOrganization_ReturnsForbid(
        string? org
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest { CallerResult = CallerResult },
            await IdempotencyHeaders(storage, instance, Guid.NewGuid()),
            org
        );

        Assert.IsType<ForbidResult>(result.Result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitMutation_WithoutInstanceChanges_LeavesVersionsAndLastChanged(
        bool processEventsOnly
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        InstanceVersionResult before = await storage.InstanceRepository.ReadVersions(
            InstanceGuid(instance),
            CancellationToken.None
        );
        InstanceMutationRequest request = processEventsOnly
            ? new InstanceMutationRequest
            {
                ProcessState = new ProcessStateUpdate
                {
                    Events =
                    [
                        new InstanceEvent
                        {
                            EventType = "process_StartTask",
                            User = new PlatformUser { OrgId = AppOrg },
                        },
                    ],
                },
            }
            : new InstanceMutationRequest { CallerResult = CallerResult };

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            request,
            await IdempotencyHeaders(storage, instance, Guid.NewGuid())
        );

        InstanceMutationResponse response = Answer(result);
        Assert.False(response.Replayed);
        Assert.Equal(request.CallerResult, response.CallerResult);
        Assert.Equal(
            before,
            await storage.InstanceRepository.ReadVersions(
                InstanceGuid(instance),
                CancellationToken.None
            )
        );
        (Instance stored, _) = await storage.InstanceRepository.GetOne(
            InstanceGuid(instance),
            false,
            CancellationToken.None
        );
        Assert.Equal(instance.LastChanged, stored.LastChanged);
        Assert.Equal(instance.LastChangedBy, stored.LastChangedBy);
        List<InstanceEvent> events = await storage.InstanceEventRepository.ListInstanceEvents(
            instance.Id,
            null,
            null,
            null
        );
        Assert.Equal(processEventsOnly ? 1 : 0, events.Count);
    }

    [Theory]
    [InlineData(CallerResult, false)]
    [InlineData(CallerResult, true)]
    [InlineData(null, true)]
    public async Task CommitMutation_Retry_AnswersWithTheCommittedCallerResultNotItsOwn(
        string? committedCallerResult,
        bool committedMutationMovesTheProcess
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        ProcessStateUpdate? processState = committedMutationMovesTheProcess
            ? MoveToTask("Task_2")
            : null;
        Answer(
            await Commit(
                storage,
                instance,
                new InstanceMutationRequest
                {
                    ProcessState = processState,
                    CallerResult = committedCallerResult,
                },
                headers
            )
        );

        InstanceMutationResponse retry = Answer(
            await Commit(
                storage,
                instance,
                new InstanceMutationRequest
                {
                    ProcessState = processState,
                    CallerResult = """{"kind":"awaitNextReply"}""",
                },
                headers
            )
        );

        Assert.True(retry.Replayed);
        Assert.Equal(committedCallerResult, retry.CallerResult);
    }

    private static InstanceMutationResponse Answer(ActionResult<InstanceMutationResponse> result) =>
        Assert.IsType<InstanceMutationResponse>(Assert.IsType<OkObjectResult>(result.Result).Value);
}
