using System.Globalization;
using Altinn.Platform.Storage.Authorization;
using Altinn.Platform.Storage.Helpers;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using Xunit;
using static LocalTest.Tests.Storage.InstanceMutationsControllerFactory;

namespace LocalTest.Tests.Storage;

public sealed class InstanceMutationsControllerReplayLookupTests
{
    private const string AppOrg = "ttd";
    private const string CallerResult = """{"kind":"completed"}""";

    [Theory]
    [InlineData(false, AppOrg)]
    [InlineData(true, AppOrg)]
    [InlineData(false, null)]
    public async Task CommitMutation_NoOperationsUnderACommittedKey_ReturnsTheReplay(
        bool committedMutationMovesTheProcess,
        string? lookupOrg
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        // The step sends the versions it read before its save, so after a process move the
        // process-state version no longer matches.
        headers[StorageHeaders.IfProcessStateVersionMatch] = (
            await ReadVersions(storage, instance)
        ).ProcessStateVersion.ToString(CultureInfo.InvariantCulture);
        await Commit(
            storage,
            instance,
            new InstanceMutationRequest
            {
                ProcessState = committedMutationMovesTheProcess ? MoveToTask("Task_2") : null,
                CallerResult = CallerResult,
            },
            headers
        );

        ActionResult<InstanceMutationResponse> lookup = await Commit(
            storage,
            instance,
            new InstanceMutationRequest(),
            headers,
            lookupOrg
        );

        InstanceMutationResponse response = Assert.IsType<InstanceMutationResponse>(
            Assert.IsType<OkObjectResult>(lookup.Result).Value
        );
        Assert.True(response.Replayed);
        Assert.Equal(CallerResult, response.CallerResult);
    }

    [Fact]
    public async Task CommitMutation_NoOperationsUnderAnUncommittedKeyAtTheExpectedVersion_ReturnsNoContentAndCommitsNothing()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        headers[StorageHeaders.IfProcessStateVersionMatch] = (
            await ReadVersions(storage, instance)
        ).ProcessStateVersion.ToString(CultureInfo.InvariantCulture);

        ActionResult<InstanceMutationResponse> lookup = await Commit(
            storage,
            instance,
            new InstanceMutationRequest(),
            headers
        );

        Assert.IsType<NoContentResult>(lookup.Result);
        ActionResult<InstanceMutationResponse> save = await Commit(
            storage,
            instance,
            new InstanceMutationRequest { CallerResult = CallerResult },
            headers
        );
        Assert.False(
            Assert
                .IsType<InstanceMutationResponse>(Assert.IsType<OkObjectResult>(save.Result).Value)
                .Replayed
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CommitMutation_UncommittedKeyAfterTheInstanceMoved_ReturnsInstanceVersionMismatch(
        bool withOperations
    )
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        await MoveTheInstance(storage, instance);

        var result = await CommitWithResponse(
            storage,
            instance,
            withOperations
                ? new InstanceMutationRequest { CallerResult = CallerResult }
                : new InstanceMutationRequest(),
            headers
        );

        await AssertVersionMismatch(storage, instance, result, "instance_version_mismatch");
    }

    [Fact]
    public async Task CommitMutation_NoOperationsUnderAnUncommittedKeyAfterTheProcessStateMoved_ReturnsProcessStateVersionMismatch()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        headers[StorageHeaders.IfProcessStateVersionMatch] = (
            (await ReadVersions(storage, instance)).ProcessStateVersion + 1
        ).ToString(CultureInfo.InvariantCulture);

        var lookup = await CommitWithResponse(
            storage,
            instance,
            new InstanceMutationRequest(),
            headers
        );

        await AssertVersionMismatch(storage, instance, lookup, "process_state_version_mismatch");
    }

    [Fact]
    public async Task CommitMutation_NoOperationsUnderAKeyTheInstanceMovedPast_ReturnsInstanceVersionMismatch()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        await Commit(
            storage,
            instance,
            new InstanceMutationRequest { CallerResult = CallerResult },
            headers
        );
        await MoveTheInstance(storage, instance);

        var lookup = await CommitWithResponse(
            storage,
            instance,
            new InstanceMutationRequest(),
            headers
        );

        await AssertVersionMismatch(storage, instance, lookup, "instance_version_mismatch");
    }

    [Fact]
    public async Task CommitMutation_NoOperationsExpectingAnotherVersionThanTheKeysMutation_ReturnsInstanceVersionMismatch()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Guid idempotencyKey = Guid.NewGuid();
        await Commit(
            storage,
            instance,
            new InstanceMutationRequest { ProcessState = MoveToTask("Task_2") },
            await IdempotencyHeaders(storage, instance, idempotencyKey)
        );

        var lookup = await CommitWithResponse(
            storage,
            instance,
            new InstanceMutationRequest(),
            await IdempotencyHeaders(storage, instance, idempotencyKey)
        );

        await AssertVersionMismatch(storage, instance, lookup, "instance_version_mismatch");
    }

    [Fact]
    public async Task CommitMutation_NoOperationsUnderAnotherInstancesKey_ReturnsConflict()
    {
        await using LocalStorageFixture storage = new();
        Instance other = await storage.CreateInstance();
        Instance instance = await storage.CreateInstance();
        Guid idempotencyKey = Guid.NewGuid();
        await Commit(
            storage,
            other,
            new InstanceMutationRequest { CallerResult = CallerResult },
            await IdempotencyHeaders(storage, other, idempotencyKey)
        );

        ActionResult<InstanceMutationResponse> lookup = await Commit(
            storage,
            instance,
            new InstanceMutationRequest(),
            await IdempotencyHeaders(storage, instance, idempotencyKey)
        );

        Assert.Equal(
            StatusCodes.Status409Conflict,
            Assert.IsType<ObjectResult>(lookup.Result).StatusCode
        );
    }

    [Fact]
    public async Task CommitMutation_NoOperationsWithoutAnIdempotencyKey_ReturnsBadRequest()
    {
        await using LocalStorageFixture storage = new();
        Instance instance = await storage.CreateInstance();
        Dictionary<string, string> headers = await IdempotencyHeaders(
            storage,
            instance,
            Guid.NewGuid()
        );
        headers.Remove(StorageHeaders.IdempotencyKey);

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest(),
            headers
        );

        Assert.IsType<BadRequestObjectResult>(result.Result);
    }

    private static async Task<ActionResult<InstanceMutationResponse>> Commit(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequest request,
        Dictionary<string, string> headers,
        string? org = AppOrg
    ) => (await CommitWithResponse(storage, instance, request, headers, org)).Result;

    private static async Task<(
        ActionResult<InstanceMutationResponse> Result,
        HttpResponse Response
    )> CommitWithResponse(
        LocalStorageFixture storage,
        Instance instance,
        InstanceMutationRequest request,
        Dictionary<string, string> headers,
        string? org = AppOrg
    )
    {
        var controller = CreateController(
            storage,
            new Mock<IAuthorization>(MockBehavior.Strict).Object,
            request,
            new Dictionary<string, string>(headers),
            org: org
        );
        ActionResult<InstanceMutationResponse> result = await controller.CommitMutation(
            501337,
            InstanceGuid(instance),
            CancellationToken.None
        );
        return (result, controller.Response);
    }

    private static async Task MoveTheInstance(LocalStorageFixture storage, Instance instance)
    {
        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest { ProcessState = MoveToTask("Task_3") },
            []
        );
        Assert.IsType<OkObjectResult>(result.Result);
    }

    private static async Task AssertVersionMismatch(
        LocalStorageFixture storage,
        Instance instance,
        (ActionResult<InstanceMutationResponse> Result, HttpResponse Response) answer,
        string expectedType
    )
    {
        ObjectResult mismatch = Assert.IsType<ObjectResult>(answer.Result.Result);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, mismatch.StatusCode);
        Assert.Equal(expectedType, Assert.IsType<ProblemDetails>(mismatch.Value).Type);
        InstanceVersionResult current = await ReadVersions(storage, instance);
        Assert.Equal(
            current.InstanceVersion.ToString(CultureInfo.InvariantCulture),
            answer.Response.Headers[StorageHeaders.InstanceVersion].ToString()
        );
        Assert.Equal(
            current.ProcessStateVersion.ToString(CultureInfo.InvariantCulture),
            answer.Response.Headers[StorageHeaders.ProcessStateVersion].ToString()
        );
    }

    private static ProcessStateUpdate MoveToTask(string taskId) =>
        new()
        {
            State = new ProcessState
            {
                Started = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                CurrentTask = new ProcessElementInfo
                {
                    ElementId = taskId,
                    AltinnTaskType = "data",
                    Flow = 2,
                },
            },
        };

    private static Task<InstanceVersionResult> ReadVersions(
        LocalStorageFixture storage,
        Instance instance
    ) => storage.InstanceRepository.ReadVersions(InstanceGuid(instance), CancellationToken.None);

    private static async Task<Dictionary<string, string>> IdempotencyHeaders(
        LocalStorageFixture storage,
        Instance instance,
        Guid idempotencyKey
    ) =>
        new()
        {
            [StorageHeaders.IdempotencyKey] = idempotencyKey.ToString(),
            [StorageHeaders.IfInstanceVersionMatch] = (
                await ReadVersions(storage, instance)
            ).InstanceVersion.ToString(CultureInfo.InvariantCulture),
        };

    private static Guid InstanceGuid(Instance instance) => Guid.Parse(instance.Id.Split('/')[1]);
}
