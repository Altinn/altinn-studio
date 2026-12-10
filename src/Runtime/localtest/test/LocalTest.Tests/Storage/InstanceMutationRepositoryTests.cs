using System.Net;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Repository;
using Xunit;

namespace LocalTest.Tests.Storage;

public sealed class InstanceMutationRepositoryTests
{
    [Fact]
    public async Task Apply_WhenCompleteConfirmationsAreUpdated_AppendsIncomingConfirmations()
    {
        await using var storage = new LocalStorageFixture();
        DateTime existingConfirmedOn = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        DateTime incomingConfirmedOn = new(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc);
        DateTime mutationLastChanged = new(2026, 1, 4, 3, 4, 5, DateTimeKind.Utc);
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor",
                completeConfirmations:
                [
                    new CompleteConfirmation
                    {
                        StakeholderId = "existing-org",
                        ConfirmedOn = existingConfirmedOn,
                    },
                ]
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );

        var incomingConfirmation = new CompleteConfirmation
        {
            StakeholderId = "incoming-org",
            ConfirmedOn = incomingConfirmedOn,
        };
        Instance instanceUpdates = CreateMutationInstance(
            instance,
            mutationLastChanged,
            "append-actor"
        );
        instanceUpdates.CompleteConfirmations = [incomingConfirmation];
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: instanceUpdates,
            InstanceUpdateProperties: [nameof(Instance.CompleteConfirmations)],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            LastChanged: mutationLastChanged,
            LastChangedBy: "append-actor"
        );

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation,
            CancellationToken.None
        );

        List<CompleteConfirmation> confirmations =
        [
            .. result.Instance.CompleteConfirmations.OrderBy(c => c.StakeholderId),
        ];
        Assert.Collection(
            confirmations,
            confirmation =>
            {
                Assert.Equal("existing-org", confirmation.StakeholderId);
                Assert.Equal(existingConfirmedOn, confirmation.ConfirmedOn);
            },
            confirmation =>
            {
                Assert.Equal("incoming-org", confirmation.StakeholderId);
                Assert.Equal(incomingConfirmedOn, confirmation.ConfirmedOn);
            }
        );
        Assert.Equal(mutationLastChanged, result.Instance.LastChanged);
        Assert.Equal("append-actor", result.Instance.LastChangedBy);
    }

    [Fact]
    public async Task Apply_WhenStakeholderConfirmsAgain_KeepsTheConfirmationItAlreadyHad()
    {
        await using var storage = new LocalStorageFixture();
        DateTime existingConfirmedOn = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        DateTime mutationLastChanged = new(2026, 1, 4, 3, 4, 5, DateTimeKind.Utc);
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor",
                completeConfirmations:
                [
                    new CompleteConfirmation
                    {
                        StakeholderId = "existing-org",
                        ConfirmedOn = existingConfirmedOn,
                    },
                ]
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );

        // What a caller that decided to confirm from a snapshot taken before the same stakeholder's
        // confirmation landed would send.
        Instance instanceUpdates = CreateMutationInstance(
            instance,
            mutationLastChanged,
            "raced-actor"
        );
        instanceUpdates.CompleteConfirmations =
        [
            new CompleteConfirmation
            {
                StakeholderId = "existing-org",
                ConfirmedOn = new DateTime(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc),
            },
        ];
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: instanceUpdates,
            InstanceUpdateProperties: [nameof(Instance.CompleteConfirmations)],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            LastChanged: mutationLastChanged,
            LastChangedBy: "raced-actor"
        );

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation,
            CancellationToken.None
        );

        CompleteConfirmation confirmation = Assert.Single(result.Instance.CompleteConfirmations);
        Assert.Equal("existing-org", confirmation.StakeholderId);
        Assert.Equal(existingConfirmedOn, confirmation.ConfirmedOn);
    }

    [Fact]
    public async Task Apply_WhenDataElementOnlyMutationHasOldInstanceTimestamp_StampsInstanceAndElementWithFreshDefaultedStamp()
    {
        await using var storage = new LocalStorageFixture();
        DateTime oldInstanceLastChanged = new(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc);
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(lastChanged: oldInstanceLastChanged, lastChangedBy: null),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        Guid dataElementId = Guid.NewGuid();
        DateTime payloadCreated = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        DateTime payloadLastChanged = new(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc);
        var dataElement = new DataElement
        {
            Id = dataElementId.ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = "attachment",
            ContentType = "text/plain",
            Created = payloadCreated,
            CreatedBy = "creator",
            LastChanged = payloadLastChanged,
            LastChangedBy = "payload-actor",
        };
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [dataElement],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: CreateMutationInstance(
                instance,
                oldInstanceLastChanged,
                lastChangedBy: null
            ),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            LastChanged: null,
            LastChangedBy: null
        );
        DateTime lowerBound = DateTime.UtcNow.AddSeconds(-1);

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation,
            CancellationToken.None
        );

        DateTime upperBound = DateTime.UtcNow.AddSeconds(1);
        DataElement createdDataElement = Assert.Single(result.Instance.Data);
        Assert.NotEqual(payloadLastChanged, createdDataElement.LastChanged);
        Assert.True(result.Instance.LastChanged > oldInstanceLastChanged);
        Assert.InRange(result.Instance.LastChanged!.Value, lowerBound, upperBound);
        Assert.Equal(result.Instance.LastChanged, createdDataElement.LastChanged);
        Assert.Null(result.Instance.LastChangedBy);
        Assert.Null(createdDataElement.LastChangedBy);
        Assert.Equal(payloadCreated, createdDataElement.Created);
        Assert.Equal("creator", createdDataElement.CreatedBy);
    }

    [Fact]
    public async Task Apply_WhenLockedDataElementDeleteEnforcesLock_ThrowsConflict()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor"
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        DataElement dataElement = (
            await storage.DataRepository.Create(
                CreateDataElement(instanceGuid, locked: true),
                cancellationToken: CancellationToken.None
            )
        ).DataElement;
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [new InstanceMutationDataElementDelete(dataElement, IgnoreLock: false)],
            InstanceUpdates: CreateMutationInstance(instance, instance.LastChanged, "delete-actor"),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            LastChanged: instance.LastChanged,
            LastChangedBy: "delete-actor"
        );

        RepositoryException exception = await Assert.ThrowsAsync<RepositoryException>(() =>
            storage.MutationRepository.Apply(instanceGuid, instanceInternalId: 0, mutation)
        );

        Assert.Equal(HttpStatusCode.Conflict, exception.StatusCodeSuggestion);
        Assert.Contains(dataElement.Id, exception.Message, StringComparison.Ordinal);
        DataElement stored = await storage.DataRepository.Read(
            instanceGuid,
            Guid.Parse(dataElement.Id)
        );
        Assert.True(stored.Locked);
    }

    [Fact]
    public async Task Apply_WhenLockedDataElementDeleteIgnoresLock_Deletes()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor"
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        DataElement dataElement = (
            await storage.DataRepository.Create(
                CreateDataElement(instanceGuid, locked: true),
                cancellationToken: CancellationToken.None
            )
        ).DataElement;
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [new InstanceMutationDataElementDelete(dataElement, IgnoreLock: true)],
            InstanceUpdates: CreateMutationInstance(instance, instance.LastChanged, "delete-actor"),
            InstanceUpdateProperties: [],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion,
            LastChanged: instance.LastChanged,
            LastChangedBy: "delete-actor"
        );

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            mutation
        );

        Assert.DoesNotContain(result.Instance.Data ?? [], element => element.Id == dataElement.Id);
    }

    [Fact]
    public async Task Apply_WhenUpdateOnlyChangesMetadata_PreservesTheContentAuthorStamp()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor"
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        DataElement dataElement = (
            await storage.DataRepository.Create(
                CreateDataElement(instanceGuid, locked: false),
                cancellationToken: CancellationToken.None
            )
        ).DataElement;
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            new InstanceMutationCommit(
                CreateDataElements: [],
                UpdateDataElements:
                [
                    new InstanceMutationDataElementUpdate(
                        Guid.Parse(dataElement.Id),
                        new Dictionary<string, object> { ["/locked"] = true },
                        null,
                        IgnoreLock: true
                    ),
                ],
                DeleteDataElements: [],
                InstanceUpdates: CreateMutationInstance(
                    instance,
                    new DateTime(2026, 1, 5, 3, 4, 5, DateTimeKind.Utc),
                    lastChangedBy: "workflow-service-owner"
                ),
                InstanceUpdateProperties: [],
                ExpectedInstanceVersion: versions.InstanceVersion,
                ExpectedProcessStateVersion: versions.ProcessStateVersion,
                LastChanged: new DateTime(2026, 1, 5, 3, 4, 5, DateTimeKind.Utc),
                LastChangedBy: "workflow-service-owner"
            ),
            CancellationToken.None
        );

        DataElement lockedElement = Assert.Single(result.Instance.Data);
        Assert.True(lockedElement.Locked);
        Assert.Equal(dataElement.LastChanged, lockedElement.LastChanged);
        Assert.Equal("creator", lockedElement.LastChangedBy);
        Assert.Equal("workflow-service-owner", result.Instance.LastChangedBy);
    }

    [Fact]
    public async Task Apply_WhenUpdateChangesContent_StampsTheMutationActor()
    {
        await using var storage = new LocalStorageFixture();
        Instance instance = await storage.InstanceRepository.Create(
            CreateInstance(
                lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
                lastChangedBy: "seed-actor"
            ),
            CancellationToken.None
        );
        Guid instanceGuid = GetInstanceGuid(instance);
        DataElement dataElement = (
            await storage.DataRepository.Create(
                CreateDataElement(instanceGuid, locked: false),
                cancellationToken: CancellationToken.None
            )
        ).DataElement;
        Guid dataElementId = Guid.Parse(dataElement.Id);
        string newBlobVersion = await storage.DataRepository.CreateBlobVersionId(
            instanceGuid,
            dataElementId,
            instance.AppId,
            instance.Org,
            storageAccountNumber: null
        );
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        DateTime mutationLastChanged = new(2026, 1, 5, 3, 4, 5, DateTimeKind.Utc);

        InstanceMutationApplyResult result = await storage.MutationRepository.Apply(
            instanceGuid,
            instanceInternalId: 0,
            new InstanceMutationCommit(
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
                                newBlobVersion
                            ),
                            ["/currentBlobVersion"] = newBlobVersion,
                        },
                        null,
                        IgnoreLock: false
                    ),
                ],
                DeleteDataElements: [],
                InstanceUpdates: CreateMutationInstance(
                    instance,
                    mutationLastChanged,
                    lastChangedBy: "patching-party"
                ),
                InstanceUpdateProperties: [],
                ExpectedInstanceVersion: versions.InstanceVersion,
                ExpectedProcessStateVersion: versions.ProcessStateVersion,
                LastChanged: mutationLastChanged,
                LastChangedBy: "patching-party"
            ),
            CancellationToken.None
        );

        DataElement updatedElement = Assert.Single(result.Instance.Data);
        Assert.Equal(newBlobVersion, updatedElement.BlobVersionId);
        Assert.Equal(mutationLastChanged, updatedElement.LastChanged);
        Assert.Equal("patching-party", updatedElement.LastChangedBy);
    }

    [Theory]
    [InlineData(ProcessStatus.Processing, false, false)]
    [InlineData(ProcessStatus.Idle, false, true)]
    [InlineData(ProcessStatus.Idle, true, false)]
    public async Task Apply_WhenTheInstanceIsHardDeleted_TakesWritesOnlyWhenItsProcessIsAndStaysIdle(
        ProcessStatus processStatus,
        bool claims,
        bool applies
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance seed = CreateInstance(
            lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
            lastChangedBy: "seed-actor"
        );
        seed.Status = new InstanceStatus
        {
            IsHardDeleted = true,
            HardDeleted = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        };
        seed.Process = new ProcessState { Status = processStatus };
        Instance instance = await storage.InstanceRepository.Create(seed, CancellationToken.None);
        Guid instanceGuid = GetInstanceGuid(instance);
        InstanceVersionResult versions = await storage.InstanceRepository.ReadVersions(
            instanceGuid
        );
        Instance instanceUpdates = CreateMutationInstance(instance, null, null);
        instanceUpdates.PresentationTexts = new Dictionary<string, string> { ["key"] = "value" };
        var mutation = new InstanceMutationCommit(
            CreateDataElements: [],
            UpdateDataElements: [],
            DeleteDataElements: [],
            InstanceUpdates: instanceUpdates,
            InstanceUpdateProperties: claims
                ? [nameof(Instance.PresentationTexts), nameof(Instance.Process)]
                : [nameof(Instance.PresentationTexts)],
            ExpectedInstanceVersion: versions.InstanceVersion,
            ExpectedProcessStateVersion: versions.ProcessStateVersion
        );
        if (claims)
        {
            instanceUpdates.Process = new ProcessState { Status = ProcessStatus.Processing };
        }

        Task<InstanceMutationApplyResult> Apply() =>
            storage.MutationRepository.Apply(instanceGuid, 0, mutation, CancellationToken.None);

        if (applies)
        {
            InstanceMutationApplyResult result = await Apply();
            Assert.Equal("value", result.Instance.PresentationTexts["key"]);
        }
        else
        {
            RepositoryException exception = await Assert.ThrowsAsync<RepositoryException>(Apply);
            Assert.Equal(HttpStatusCode.NotFound, exception.StatusCodeSuggestion);
        }
    }

    [Theory]
    [InlineData(ProcessStatus.Processing, false)]
    [InlineData(ProcessStatus.Idle, true)]
    public async Task UpdateDataValues_WhenTheInstanceIsHardDeleted_WritesOnlyWhenItsProcessIsIdle(
        ProcessStatus processStatus,
        bool writes
    )
    {
        await using var storage = new LocalStorageFixture();
        Instance seed = CreateInstance(
            lastChanged: new DateTime(2026, 1, 1, 3, 4, 5, DateTimeKind.Utc),
            lastChangedBy: "seed-actor"
        );
        seed.Status = new InstanceStatus
        {
            IsHardDeleted = true,
            HardDeleted = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        };
        seed.Process = new ProcessState { Status = processStatus };
        Instance instance = await storage.InstanceRepository.Create(seed, CancellationToken.None);
        Guid instanceGuid = GetInstanceGuid(instance);

        Task<(Instance Instance, InstanceVersionResult Versions)> Update() =>
            storage.InstanceRepository.UpdateDataValues(
                instanceGuid,
                new Dictionary<string, string> { ["key"] = "value" },
                CancellationToken.None
            );

        if (writes)
        {
            (Instance updated, _) = await Update();
            Assert.Equal("value", updated.DataValues["key"]);
        }
        else
        {
            RepositoryException exception = await Assert.ThrowsAsync<RepositoryException>(Update);
            Assert.Equal(HttpStatusCode.NotFound, exception.StatusCodeSuggestion);
        }
    }

    private static Instance CreateInstance(
        DateTime lastChanged,
        string? lastChangedBy,
        List<CompleteConfirmation>? completeConfirmations = null
    ) =>
        new()
        {
            InstanceOwner = new InstanceOwner { PartyId = "501337" },
            Org = "ttd",
            AppId = "ttd/localtest-repository-tests",
            Created = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            Status = new InstanceStatus(),
            LastChanged = lastChanged,
            LastChangedBy = lastChangedBy,
            CompleteConfirmations = completeConfirmations,
        };

    private static Instance CreateMutationInstance(
        Instance instance,
        DateTime? lastChanged,
        string? lastChangedBy
    ) =>
        new()
        {
            Id = instance.Id,
            InstanceOwner = instance.InstanceOwner,
            Org = instance.Org,
            AppId = instance.AppId,
            Created = instance.Created,
            LastChanged = lastChanged,
            LastChangedBy = lastChangedBy,
        };

    private static DataElement CreateDataElement(Guid instanceGuid, bool locked) =>
        new()
        {
            Id = Guid.NewGuid().ToString(),
            InstanceGuid = instanceGuid.ToString(),
            DataType = "attachment",
            ContentType = "text/plain",
            Created = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            CreatedBy = "creator",
            LastChanged = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            LastChangedBy = "creator",
            Locked = locked,
        };

    private static Guid GetInstanceGuid(Instance instance) => Guid.Parse(instance.Id.Split('/')[1]);
}
