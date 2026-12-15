using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Microsoft.AspNetCore.Mvc;
using Xunit;
using static LocalTest.Tests.Storage.InstanceMutationsControllerFactory;

namespace LocalTest.Tests.Storage;

public sealed class InstanceMutationsControllerSubstatusTests
{
    [Fact]
    public async Task CommitMutation_SubstatusFromTheAppOwner_SetsItAndRecordsSubstatusUpdated()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest
            {
                Substatus = new Substatus
                {
                    Label = "substatus.received",
                    Description = "substatus.received.description",
                },
            },
            []
        );

        Assert.IsType<OkObjectResult>(result.Result);
        Instance stored = await GetStoredInstance(storage, instance);
        Assert.Equal("substatus.received", stored.Status.Substatus.Label);
        Assert.Equal("substatus.received.description", stored.Status.Substatus.Description);
        InstanceEvent instanceEvent = Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
        Assert.Equal(InstanceEventType.SubstatusUpdated.ToString(), instanceEvent.EventType);
    }

    [Fact]
    public async Task CommitMutation_SubstatusWithProcessEnd_KeepsTheArchiveStatus()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        DateTime processEnded = new(2026, 6, 7, 8, 9, 10, DateTimeKind.Utc);

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest
            {
                ProcessState = new ProcessStateUpdate
                {
                    State = new ProcessState
                    {
                        Started = new DateTime(2026, 6, 7, 8, 0, 0, DateTimeKind.Utc),
                        StartEvent = "StartEvent_1",
                        Ended = processEnded,
                        EndEvent = "EndEvent_1",
                    },
                },
                Substatus = new Substatus { Label = "substatus.received" },
            },
            []
        );

        Assert.IsType<OkObjectResult>(result.Result);
        Instance stored = await GetStoredInstance(storage, instance);
        Assert.True(stored.Status.IsArchived);
        Assert.Equal(processEnded, stored.Status.Archived);
        Assert.Equal("substatus.received", stored.Status.Substatus.Label);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("other-org")]
    public async Task CommitMutation_SubstatusFromAUserOrAnotherOrg_ReturnsForbid(string? org)
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            new InstanceMutationRequest
            {
                Substatus = new Substatus { Label = "substatus.received" },
            },
            [],
            org
        );

        Assert.IsType<ForbidResult>(result.Result);
    }

    public static TheoryData<InstanceMutationRequest, string> InvalidSubstatusRequests =>
        new()
        {
            {
                new InstanceMutationRequest { Substatus = new Substatus { Label = "" } },
                "substatus.label is required."
            },
            {
                new InstanceMutationRequest
                {
                    Substatus = new Substatus { Description = "no label" },
                },
                "substatus.label is required."
            },
            {
                // Storage validates the substatus before the caller result, which here lacks its idempotency key.
                new InstanceMutationRequest
                {
                    Substatus = new Substatus { Label = "" },
                    CallerResult = "result",
                },
                "substatus.label is required."
            },
            {
                new InstanceMutationRequest
                {
                    DeleteInstance = new InstanceMutationDeleteInstance { Hard = true },
                    Substatus = new Substatus { Label = "deleted" },
                },
                "deleteInstance cannot be combined with other aggregate mutation operations."
            },
        };

    [Theory]
    [MemberData(nameof(InvalidSubstatusRequests))]
    public async Task CommitMutation_InvalidSubstatusRequest_ReturnsBadRequest(
        InstanceMutationRequest request,
        string message
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();

        ActionResult<InstanceMutationResponse> result = await Commit(
            storage,
            instance,
            request,
            []
        );

        Assert.Equal(message, Assert.IsType<BadRequestObjectResult>(result.Result).Value);
    }

    private static async Task<Instance> GetStoredInstance(
        LocalStorageFixture storage,
        Instance instance
    )
    {
        (Instance stored, _) = await storage.InstanceRepository.GetOne(
            InstanceGuid(instance),
            false,
            CancellationToken.None
        );
        return stored;
    }
}
