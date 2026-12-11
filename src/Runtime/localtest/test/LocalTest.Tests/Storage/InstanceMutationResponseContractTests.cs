using System.Security.Cryptography;
using System.Text;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;
using LocalTest.Services.Storage.Implementation;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LocalTest.Tests.Storage;

public class InstanceMutationResponseContractTests
{
    [Fact]
    public async Task CreateUpdateAndReplay_ResponseSnapshotCarriesBlobVersionId()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceVersionResult initialVersions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        Guid dataElementId = Guid.NewGuid();
        string createBlobVersion = await storage.DataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            storageAccountNumber: null
        );
        const string idempotencyKey = "content-etag-create";
        var createMutation = new InstanceMutationCommit(
            CreateDataElements:
            [
                new DataElement
                {
                    Id = dataElementId.ToString(),
                    InstanceGuid = instanceGuid.ToString(),
                    DataType = "attachment",
                    ContentType = "text/plain",
                    BlobStoragePath = BlobRepository.GetVersionedBlobPath(
                        instance.AppId,
                        instanceGuid.ToString(),
                        createBlobVersion
                    ),
                    Created = DateTime.UtcNow,
                    LastChanged = DateTime.UtcNow,
                },
            ],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: MutationInstance(instance),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: initialVersions.InstanceVersion,
            ExpectedProcessStateVersion: initialVersions.ProcessStateVersion,
            IdempotencyKey: idempotencyKey
        );

        InstanceMutationApplyResult created = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            createMutation
        );

        AssertSnapshotWireContract(created, createBlobVersion);

        InstanceMutationApplyResult replayed = await storage.MutationRepository.FindCommittedMutation(
            instanceGuid,
            initialVersions.InstanceVersion,
            idempotencyKey
        );

        Assert.True(replayed.Replayed);
        AssertSnapshotWireContract(replayed, createBlobVersion);

        string updateBlobVersion = await storage.DataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            storageAccountNumber: null
        );
        var updateMutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements:
            [
                new InstanceMutationDataElementUpdate(
                    dataElementId,
                    new Dictionary<string, object>
                    {
                        ["/blobStoragePath"] = BlobRepository.GetVersionedBlobPath(
                            instance.AppId,
                            instanceGuid.ToString(),
                            updateBlobVersion
                        ),
                        ["/currentBlobVersion"] = updateBlobVersion,
                        ["/filename"] = "updated.txt",
                    },
                    createBlobVersion,
                    IgnoreLock: false
                ),
            ],
            DeleteDataElements: [],
            InstanceUpdates: MutationInstance(created.Instance),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: created.Versions.InstanceVersion,
            ExpectedProcessStateVersion: created.Versions.ProcessStateVersion
        );

        InstanceMutationApplyResult updated = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            updateMutation
        );

        AssertSnapshotWireContract(updated, updateBlobVersion);
    }

    [Fact]
    public async Task Apply_PersistsCommitInstanceEvents_AndReplayAddsNone()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceVersionResult initialVersions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        Guid dataElementId = Guid.NewGuid();
        string blobVersion = await storage.DataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            storageAccountNumber: null
        );
        const string idempotencyKey = "in-commit-created-event";
        var mutation = new InstanceMutationCommit(
            CreateDataElements:
            [
                new DataElement
                {
                    Id = dataElementId.ToString(),
                    InstanceGuid = instanceGuid.ToString(),
                    DataType = "attachment",
                    ContentType = "text/plain",
                    BlobStoragePath = BlobRepository.GetVersionedBlobPath(
                        instance.AppId,
                        instanceGuid.ToString(),
                        blobVersion
                    ),
                    Created = DateTime.UtcNow,
                    LastChanged = DateTime.UtcNow,
                },
            ],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: MutationInstance(instance),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: initialVersions.InstanceVersion,
            ExpectedProcessStateVersion: initialVersions.ProcessStateVersion,
            InstanceEvents:
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.Created.ToString(),
                    InstanceId = instance.Id,
                    InstanceOwnerPartyId = instance.InstanceOwner.PartyId,
                    DataId = dataElementId.ToString(),
                    Created = DateTime.UtcNow,
                },
            ],
            IdempotencyKey: idempotencyKey
        );

        InstanceMutationApplyResult applied = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.False(applied.Replayed);
        InstanceEvent persistedEvent = Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
        Assert.Equal(InstanceEventType.Created.ToString(), persistedEvent.EventType);
        Assert.Equal(dataElementId.ToString(), persistedEvent.DataId);

        InstanceMutationApplyResult replayed = await storage.MutationRepository.FindCommittedMutation(
            instanceGuid,
            initialVersions.InstanceVersion,
            idempotencyKey
        );

        Assert.True(replayed.Replayed);
        Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task Apply_WhenReadingTheResultFailsAfterTheCommit_KeepsTheRecordSoTheRetryAddsNoEvent()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        // Only the read of the result lists the instance's data elements, so an unreadable one fails it alone.
        string dataFolder = Path.Combine(
            storage.Root,
            storage.Settings.DocumentDbFolder,
            storage.Settings.DataCollectionFolder,
            instanceGuid.ToString()
        );
        Directory.CreateDirectory(dataFolder);
        string unreadable = Path.Combine(dataFolder, "unreadable.json");
        await File.WriteAllTextAsync(unreadable, "not json");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            storage.MutationRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
        );
        File.Delete(unreadable);
        InstanceMutationApplyResult retried = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.True(retried.Replayed);
        Assert.Equal("""{"kind":"completed"}""", retried.CallerResult);
        Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task Apply_RequestAbortedAtTheRecordWrite_CommitsSoTheRetryIsReplayed()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        // Without a version file, as for an instance stored before Localtest kept versions, the read of
        // the versions does not look at the token, so the record write is the first step that does.
        File.Delete(
            Path.Combine(
                storage.Root,
                storage.Settings.DocumentDbFolder,
                storage.Settings.DataCollectionFolder,
                instanceGuid.ToString(),
                ".instanceversions",
                "versions.json"
            )
        );
        using CancellationTokenSource requestAborted = new();
        await requestAborted.CancelAsync();

        await ApplyIgnoringCancellation(
            storage.MutationRepository,
            instanceGuid,
            mutation,
            requestAborted.Token
        );
        InstanceMutationApplyResult retried = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.True(retried.Replayed);
        Assert.Equal(mutation.CallerResult, retried.CallerResult);
        Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task Apply_RequestAbortedAfterTheChanges_CommitsSoTheRetryIsReplayed()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        using CancellationTokenSource requestAborted = new();
        InstanceMutationRepository abortingRepository = MutationRepositoryWithEvents(
            storage,
            new EventRepositoryWithInsertHook(
                storage.InstanceEventRepository,
                afterInsert: requestAborted.Cancel
            )
        );

        await ApplyIgnoringCancellation(
            abortingRepository,
            instanceGuid,
            mutation,
            requestAborted.Token
        );
        InstanceMutationApplyResult retried = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.True(retried.Replayed);
        Assert.Equal(mutation.CallerResult, retried.CallerResult);
        Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task Apply_WhenTheMutationFails_LeavesNoRecordSoTheRetryIsApplied()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        InstanceMutationRepository failingRepository = MutationRepositoryWithEvents(
            storage,
            new EventRepositoryWithInsertHook(
                storage.InstanceEventRepository,
                beforeInsert: () => throw new IOException("The event could not be stored.")
            )
        );

        await Assert.ThrowsAsync<IOException>(() =>
            failingRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
        );
        InstanceMutationApplyResult retried = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.False(retried.Replayed);
        Assert.Single(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task FindCommittedMutation_DuringAFailingSaveUnderTheKey_WaitsAndFindsNothing()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        InstanceMutationRepository failingRepository = MutationRepositoryWithEvents(
            storage,
            new EventRepositoryWithInsertHook(
                storage.InstanceEventRepository,
                beforeInsert: () => throw new IOException("The event could not be stored.")
            )
        );
        string recordPath = IdempotencyRecordPath(storage, mutation.IdempotencyKey);
        Task<InstanceMutationApplyResult>? save = null;
        Task<InstanceMutationApplyResult>? lookup = null;

        // Holding the instance lock stops the save after it has written its record. A lookup that does
        // not wait for the save's locks finds the record and reports the save as committed.
        await storage.InstanceRepository.RunWithInstanceLock(
            instance,
            async () =>
            {
                save = Task.Run(() =>
                    failingRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
                );
                for (int poll = 0; poll < 500 && !File.Exists(recordPath); poll++)
                {
                    await Task.Delay(10);
                }
                Assert.True(File.Exists(recordPath));
                lookup = Task.Run(() =>
                    storage.MutationRepository.FindCommittedMutation(
                        instanceGuid,
                        mutation.ExpectedInstanceVersion!.Value,
                        mutation.IdempotencyKey
                    )
                );
                await Task.WhenAny(lookup, Task.Delay(TimeSpan.FromMilliseconds(300)));
                return true;
            }
        );

        await Assert.ThrowsAsync<IOException>(() => save!);
        Assert.Null(await lookup!);
    }

    [Fact]
    public async Task Apply_UnderAKeyWhoseRecordIsEmpty_IsRefusedAsAVersionMismatch()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceMutationCommit mutation = await EventAndCallerResultMutation(storage, instance);
        // What a Localtest stopped in the middle of writing a record leaves behind.
        string recordPath = IdempotencyRecordPath(storage, mutation.IdempotencyKey);
        Directory.CreateDirectory(Path.GetDirectoryName(recordPath)!);
        await File.WriteAllTextAsync(recordPath, "");

        await Assert.ThrowsAsync<InstanceVersionMismatchException>(() =>
            storage.MutationRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
        );
        Assert.Empty(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    [Fact]
    public async Task Apply_VersionMismatch_PersistsNoInstanceEvents()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.CreateInstance();
        Guid instanceGuid = Guid.Parse(instance.Id.Split('/')[1]);
        InstanceVersionResult initialVersions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: MutationInstance(instance),
            InstanceUpdateProperties: [nameof(Instance.PresentationTexts)],
            ExpectedInstanceVersion: initialVersions.InstanceVersion + 1,
            ExpectedProcessStateVersion: initialVersions.ProcessStateVersion,
            InstanceEvents:
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.Saved.ToString(),
                    InstanceId = instance.Id,
                    InstanceOwnerPartyId = instance.InstanceOwner.PartyId,
                    Created = DateTime.UtcNow,
                },
            ]
        );

        await Assert.ThrowsAsync<InstanceVersionMismatchException>(() =>
            storage.MutationRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
        );

        Assert.Empty(
            await storage.InstanceEventRepository.ListInstanceEvents(instance.Id, null, null, null)
        );
    }

    private static void AssertSnapshotWireContract(
        InstanceMutationApplyResult result,
        string expectedBlobVersionId
    )
    {
        InstanceMutationResponse response = new()
        {
            Instance = result.Instance,
            CreatedDataElementIds = [.. result.CreatedDataElementIds],
            Replayed = result.Replayed,
        };

        JObject json = JObject.Parse(JsonConvert.SerializeObject(response));
        DataElement dataElement = Assert.Single(result.Instance.Data);

        Assert.Equal(response.Instance.Id, json["instance"]?["id"]?.Value<string>());
        Assert.Equal(expectedBlobVersionId, dataElement.BlobVersionId);
        Assert.Equal(
            expectedBlobVersionId,
            json["instance"]?["data"]?[0]?["blobVersionId"]?.Value<string>()
        );
    }

    // Events and a caller result alone leave the instance version as it is, so only the record tells a
    // retry that the mutation committed.
    private static async Task<InstanceMutationCommit> EventAndCallerResultMutation(
        LocalStorageFixture storage,
        Instance instance
    )
    {
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            Guid.Parse(instance.Id.Split('/')[1])
        );
        return new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: MutationInstance(instance),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            InstanceEvents:
            [
                new InstanceEvent
                {
                    EventType = InstanceEventType.Saved.ToString(),
                    InstanceId = instance.Id,
                    InstanceOwnerPartyId = instance.InstanceOwner.PartyId,
                    Created = DateTime.UtcNow,
                },
            ],
            IdempotencyKey: Guid.NewGuid().ToString(),
            CallerResult: """{"kind":"completed"}"""
        );
    }

    // The request may still be answered after the commit, or fail reading its result once the token is
    // cancelled.
    private static async Task ApplyIgnoringCancellation(
        InstanceMutationRepository repository,
        Guid instanceGuid,
        InstanceMutationCommit mutation,
        CancellationToken cancellationToken
    )
    {
        try
        {
            await repository.Apply(instanceGuid, instanceInternalId: 0, mutation, cancellationToken);
        }
        catch (OperationCanceledException) { }
    }

    private static string IdempotencyRecordPath(LocalStorageFixture storage, string idempotencyKey) =>
        Path.Combine(
            storage.Root + storage.Settings.DocumentDbFolder,
            ".mutationidempotency",
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey))) + ".json"
        );

    private static InstanceMutationRepository MutationRepositoryWithEvents(
        LocalStorageFixture storage,
        IInstanceEventRepository instanceEventRepository
    ) =>
        new(
            Options.Create(storage.Settings),
            storage.InstanceRepository,
            storage.DataRepository,
            NullLogger<InstanceMutationRepository>.Instance,
            instanceEventRepository
        );

    private static Instance MutationInstance(Instance instance) =>
        new()
        {
            Id = instance.Id,
            InstanceOwner = instance.InstanceOwner,
            Org = instance.Org,
            AppId = instance.AppId,
            Created = instance.Created,
            LastChanged = instance.LastChanged,
            LastChangedBy = instance.LastChangedBy,
        };

    private sealed class EventRepositoryWithInsertHook(
        IInstanceEventRepository inner,
        Func<Task>? beforeInsert = null,
        Action? afterInsert = null
    ) : IInstanceEventRepository
    {
        public async Task<InstanceEvent> InsertInstanceEvent(
            InstanceEvent instanceEvent,
            Instance? instance = null
        )
        {
            if (beforeInsert is not null)
            {
                await beforeInsert();
            }

            InstanceEvent inserted = await inner.InsertInstanceEvent(instanceEvent, instance);
            afterInsert?.Invoke();
            return inserted;
        }

        public Task<InstanceEvent> GetOneEvent(string instanceId, Guid eventGuid) =>
            inner.GetOneEvent(instanceId, eventGuid);

        public Task<List<InstanceEvent>> ListInstanceEvents(
            string instanceId,
            string[] eventTypes,
            DateTime? fromDateTime,
            DateTime? toDateTime
        ) => inner.ListInstanceEvents(instanceId, eventTypes, fromDateTime, toDateTime);

        public Task<int> DeleteAllInstanceEvents(string instanceId) =>
            inner.DeleteAllInstanceEvents(instanceId);
    }
}
