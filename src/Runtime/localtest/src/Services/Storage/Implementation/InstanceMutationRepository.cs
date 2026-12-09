#nullable disable

using System.Net;
using System.Security.Cryptography;
using System.Text;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;
using Altinn.Platform.Storage.Repository;
using LocalTest.Configuration;
using Microsoft.Extensions.Options;
using Newtonsoft.Json;

namespace LocalTest.Services.Storage.Implementation;

public sealed class InstanceMutationRepository(
    IOptions<LocalPlatformSettings> localPlatformSettings,
    IInstanceRepository instanceRepository,
    IDataRepository dataRepository,
    ILogger<InstanceMutationRepository> logger,
    IInstanceEventRepository instanceEventRepository = null
) : IInstanceMutationRepository
{
    private static readonly PartitionedAsyncLock _aggregateLocks = new PartitionedAsyncLock();
    private static readonly PartitionedAsyncLock _idempotencyKeyLocks = new PartitionedAsyncLock();
    private static readonly PartitionedAsyncLock _preparedLocks = new PartitionedAsyncLock();

    /// <summary>
    /// The format of the stored <see cref="PreparedInstanceMutationPlan"/>. Change it whenever the plan record or the
    /// shape this repository applies changes, so that plans of the earlier format read as gone instead of being
    /// committed in a shape the repository no longer takes.
    /// </summary>
    private const int PreparedPlanFormat = 1;

    // The types of the update properties that UpdateWithoutVersionBump reads, to restore them from a stored plan.
    private static readonly Dictionary<string, Type> _updatePropertyTypes = new(StringComparer.Ordinal)
    {
        ["/contentType"] = typeof(string),
        ["/deleteStatus"] = typeof(DeleteStatus),
        ["/filename"] = typeof(string),
        ["/fileScanResult"] = typeof(FileScanResult),
        ["/blobStoragePath"] = typeof(string),
        ["/currentBlobVersion"] = typeof(string),
        ["/isRead"] = typeof(bool),
        ["/lastChangedBy"] = typeof(string),
        ["/lastChanged"] = typeof(DateTime),
        ["/locked"] = typeof(bool),
        ["/refs"] = typeof(List<Guid>),
        ["/references"] = typeof(List<Reference>),
        ["/size"] = typeof(long),
        ["/tags"] = typeof(List<string>),
        ["/userDefinedMetadata"] = typeof(List<KeyValueEntry>),
        ["/metadata"] = typeof(List<KeyValueEntry>),
    };

    private readonly LocalPlatformSettings _localPlatformSettings = localPlatformSettings.Value;
    private readonly IInstanceRepository _instanceRepository = instanceRepository;
    private readonly IDataRepository _dataRepository = dataRepository;
    private readonly InstanceRepository _localInstanceRepository =
        instanceRepository as InstanceRepository
        ?? throw new InvalidOperationException(
            $"{nameof(InstanceMutationRepository)} requires LocalTest {nameof(InstanceRepository)}."
        );
    private readonly DataRepository _localDataRepository =
        dataRepository as DataRepository
        ?? throw new InvalidOperationException(
            $"{nameof(InstanceMutationRepository)} requires LocalTest {nameof(DataRepository)}."
        );
    private readonly ILogger<InstanceMutationRepository> _logger = logger;
    private readonly IInstanceEventRepository _instanceEventRepository = instanceEventRepository;

    public async Task<InstanceMutationApplyResult> TryReplayAdmission(
        Guid instanceGuid,
        int expectedInstanceVersion,
        int currentInstanceVersion,
        int currentProcessStateVersion,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    )
    {
        using IDisposable aggregateLock = await _aggregateLocks.Lock(instanceGuid.ToString());
        using IDisposable idempotencyKeyLock = await _idempotencyKeyLocks.Lock(idempotencyKey);
        InstanceVersionResult lockedCurrentVersions = await _instanceRepository.ReadVersions(
            instanceGuid,
            cancellationToken
        );

        return await TryReplayIdempotentMutation(
            instanceGuid,
            lockedCurrentVersions,
            expectedInstanceVersion,
            idempotencyKey,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public async Task<InstanceMutationApplyResult> FindCommittedMutation(
        Guid instanceGuid,
        int expectedInstanceVersion,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    )
    {
        using IDisposable aggregateLock = await _aggregateLocks.Lock(instanceGuid.ToString());
        using IDisposable idempotencyKeyLock = await _idempotencyKeyLocks.Lock(idempotencyKey);
        if (await ReadIdempotencyRecord(idempotencyKey, cancellationToken) is null)
        {
            return null;
        }

        InstanceVersionResult currentVersions = await _instanceRepository.ReadVersions(
            instanceGuid,
            cancellationToken
        );
        return await TryReplayIdempotentMutation(
            instanceGuid,
            currentVersions,
            expectedInstanceVersion,
            idempotencyKey,
            cancellationToken
        );
    }

    /// <inheritdoc/>
    public async Task<InstanceMutationApplyResult> Prepare(
        Guid instanceGuid,
        long instanceInternalId,
        Guid preparedMutationId,
        string preparedBy,
        DateTime expires,
        InstanceMutationCommit mutation,
        IReadOnlyList<PreparedFileScan> fileScans,
        CancellationToken cancellationToken = default
    )
    {
        NormalizeMutationPayload(mutation);
        DeleteExpiredPrepared();

        // The plan is stored as the controller built it, before the check below stamps the writes.
        IReadOnlyList<string> instanceUpdateProperties = mutation.InstanceUpdateProperties ?? [];
        PreparedInstanceMutation prepared = new(
            preparedMutationId,
            instanceGuid,
            new InstanceVersionResult(
                mutation.ExpectedInstanceVersion
                    ?? throw new InvalidOperationException("A prepare needs the instance version."),
                mutation.ExpectedProcessStateVersion
                    ?? throw new InvalidOperationException("A prepare needs the process state version.")
            ),
            preparedBy,
            expires,
            new PreparedInstanceMutationPlan(
                [.. mutation.CreateDataElements ?? []],
                [.. mutation.UnlistedCreateDataElements ?? []],
                [
                    .. (mutation.UpdateDataElements ?? []).Select(update => new PreparedDataElementUpdate(
                        update.DataElementId,
                        new Dictionary<string, object>(update.Properties, StringComparer.Ordinal),
                        update.ExpectedCurrentBlobVersion,
                        update.IgnoreLock
                    )),
                ],
                [
                    .. (mutation.DeleteDataElements ?? []).Select(delete => new PreparedDataElementDelete(
                        delete.DataElement,
                        delete.IgnoreLock
                    )),
                ],
                [.. mutation.InstanceEvents ?? []],
                instanceUpdateProperties.Contains(nameof(Instance.DataValues))
                    ? mutation.InstanceUpdates.DataValues
                    : null,
                instanceUpdateProperties.Contains(nameof(Instance.PresentationTexts))
                    ? mutation.InstanceUpdates.PresentationTexts
                    : null,
                mutation.LastChangedBy,
                [.. (mutation.DeleteDataElements ?? []).Select(delete => Guid.Parse(delete.DataElement.Id))],
                fileScans
            )
        );
        string serializedPrepared = SerializePrepared(prepared);

        (DateTime mutationLastChanged, string mutationLastChangedBy) = GetMutationStamp(mutation);
        using IDisposable aggregateLock = await _aggregateLocks.Lock(instanceGuid.ToString());

        // Storage runs the commit's function in a transaction it rolls back. LocalTest applies the mutation under the
        // locks a commit takes, reads the instance, and puts the files back as they were.
        Instance preview = null;
        await _localInstanceRepository.RunWithInstanceLock(
            mutation.InstanceUpdates,
            () =>
                InstanceVersionMetadataStore.Mutate(
                    _localPlatformSettings,
                    instanceGuid,
                    mutation.ExpectedInstanceVersion,
                    mutation.ExpectedProcessStateVersion,
                    bumpInstanceVersion: false,
                    bumpProcessStateVersion: false,
                    async () =>
                    {
                        MutationSnapshot snapshot = CreateMutationSnapshot(
                            instanceGuid,
                            mutation.InstanceUpdates
                        );
                        try
                        {
                            await ApplyMutationUnderVersionLock(
                                instanceGuid,
                                instanceInternalId,
                                mutation,
                                mutationLastChanged,
                                mutationLastChangedBy,
                                instanceLockHeld: true,
                                cancellationToken
                            );
                            (preview, _) = await _localInstanceRepository.GetOneWithoutLock(
                                instanceGuid,
                                true,
                                cancellationToken
                            );
                        }
                        finally
                        {
                            RestoreSnapshot(snapshot);
                            DeleteSnapshot(snapshot);
                        }
                    },
                    cancellationToken
                )
        );

        string path = GetPreparedPath(preparedMutationId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, serializedPrepared, cancellationToken);

        return new InstanceMutationApplyResult(
            false,
            GetCreatedDataElementIds(mutation),
            preview,
            prepared.BaseVersions
        );
    }

    /// <inheritdoc/>
    public async Task<PreparedInstanceMutation> ReadPrepared(
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken = default
    )
    {
        string path = GetPreparedPath(preparedMutationId);
        if (!File.Exists(path))
        {
            return null;
        }

        StoredPreparedMutation stored = JsonConvert.DeserializeObject<StoredPreparedMutation>(
            await File.ReadAllTextAsync(path, cancellationToken)
        );
        if (stored?.Prepared is not { } prepared
            || stored.Format != PreparedPlanFormat
            || prepared.InstanceGuid != instanceGuid
        )
        {
            return null;
        }

        return prepared with
        {
            Plan = prepared.Plan with
            {
                UpdateElements =
                [
                    .. prepared.Plan.UpdateElements.Select(update => update with
                    {
                        Properties = RestorePropertyTypes(update.Properties),
                    }),
                ],
            },
        };
    }

    /// <inheritdoc/>
    public async Task DeletePrepared(
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken = default
    )
    {
        // Storage deletes the row in a transaction of its own, which waits for a commit that holds it. LocalTest takes
        // the lock the commit takes, so a discard cannot answer while a commit that read the plan is still applying it.
        using IDisposable preparedLock = await _preparedLocks.Lock(preparedMutationId);
        if (await ReadPrepared(instanceGuid, preparedMutationId, cancellationToken) is not null)
        {
            File.Delete(GetPreparedPath(preparedMutationId));
        }
    }

    /// <inheritdoc/>
    public async Task<InstanceMutationApplyResult> CommitPrepared(
        Instance instance,
        long instanceInternalId,
        PreparedInstanceMutation prepared,
        ProcessState claimedProcess,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    )
    {
        // Storage reads, applies and removes the prepared mutation in one transaction, so a second commit of it under
        // another key finds it gone. LocalTest holds a lock on the prepared mutation for the same.
        using IDisposable preparedLock = await _preparedLocks.Lock(prepared.Id);
        Guid instanceGuid = prepared.InstanceGuid;
        PreparedInstanceMutation current = await ReadPrepared(instanceGuid, prepared.Id, cancellationToken);
        if (current is null)
        {
            throw new PreparedInstanceMutationNotFoundException();
        }

        if (current.Expires <= DateTime.UtcNow)
        {
            throw new PreparedInstanceMutationExpiredException();
        }

        PreparedInstanceMutationPlan plan = current.Plan;
        List<string> instanceUpdateProperties = [];
        if (plan.PresentationTexts?.Count > 0)
        {
            instanceUpdateProperties.Add(nameof(Instance.PresentationTexts));
        }

        if (plan.DataValues?.Count > 0)
        {
            instanceUpdateProperties.Add(nameof(Instance.DataValues));
        }

        if (claimedProcess is not null)
        {
            instanceUpdateProperties.Add(nameof(Instance.Process));
        }

        Instance instanceUpdates = new()
        {
            Id = instance.Id,
            InstanceOwner = instance.InstanceOwner,
            Org = instance.Org,
            AppId = instance.AppId,
            Created = instance.Created,
            Process = claimedProcess ?? instance.Process,
            PresentationTexts = plan.PresentationTexts,
            DataValues = plan.DataValues,
        };

        InstanceMutationApplyResult result = await Apply(
            instanceGuid,
            instanceInternalId,
            new InstanceMutationCommit(
                plan.CreateElements,
                [
                    .. plan.UpdateElements.Select(update => new InstanceMutationDataElementUpdate(
                        update.DataElementId,
                        update.Properties,
                        update.ExpectedCurrentBlobVersion,
                        update.IgnoreLock
                    )),
                ],
                [
                    .. plan.DeleteElements.Select(delete => new InstanceMutationDataElementDelete(
                        delete.DataElement,
                        delete.IgnoreLock
                    )),
                ],
                instanceUpdates,
                instanceUpdateProperties,
                current.BaseVersions.InstanceVersion,
                current.BaseVersions.ProcessStateVersion,
                claimedProcess,
                plan.Events,
                idempotencyKey,
                // The prepared writes are the preparer's, so the commit records them as theirs, at its own time.
                DateTime.UtcNow,
                plan.LastChangedBy,
                plan.UnlistedCreateElements
            ),
            cancellationToken
        );

        File.Delete(GetPreparedPath(prepared.Id));
        return result;
    }

    public async Task<InstanceMutationApplyResult> Apply(
        Guid instanceGuid,
        long instanceInternalId,
        InstanceMutationCommit mutation,
        CancellationToken cancellationToken = default
    )
    {
        NormalizeMutationPayload(mutation);
        (DateTime mutationLastChanged, string mutationLastChangedBy) = GetMutationStamp(mutation);
        using IDisposable aggregateLock = await _aggregateLocks.Lock(instanceGuid.ToString());

        if (_instanceEventRepository is null && mutation.InstanceEvents?.Count > 0)
        {
            throw new InvalidOperationException(
                "Instance event repository is required when aggregate mutations include instance events."
            );
        }

        InstanceMutationApplyResult result;
        string idempotencyRecordPath = null;
        IDisposable idempotencyKeyLock = null;

        try
        {
            if (
                !string.IsNullOrWhiteSpace(mutation.IdempotencyKey)
                && mutation.ExpectedInstanceVersion is not null
            )
            {
                idempotencyKeyLock = await _idempotencyKeyLocks.Lock(mutation.IdempotencyKey);
            }

            InstanceVersionResult currentVersions = await _instanceRepository.ReadVersions(
                instanceGuid,
                cancellationToken
            );

            if (
                !string.IsNullOrWhiteSpace(mutation.IdempotencyKey)
                && mutation.ExpectedInstanceVersion is { } previousInstanceVersion
            )
            {
                int producedInstanceVersion = currentVersions.InstanceVersion + 1;
                var freshRecord = new InstanceMutationIdempotencyRecord(
                    instanceGuid,
                    previousInstanceVersion,
                    producedInstanceVersion,
                    GetCreatedDataElementIds(mutation)
                );

                (bool inserted, string path) = await TryWriteIdempotencyRecord(
                    mutation.IdempotencyKey,
                    freshRecord,
                    cancellationToken
                );
                idempotencyRecordPath = inserted ? path : null;
                if (!inserted)
                {
                    return await TryReplayIdempotentMutation(
                        instanceGuid,
                        currentVersions,
                        previousInstanceVersion,
                        mutation.IdempotencyKey,
                        cancellationToken
                    );
                }
            }

            InstanceVersionResult producedVersions;
            if (HasStoredInstanceUpdate(mutation))
            {
                producedVersions = await _localInstanceRepository.RunWithInstanceLock(
                    mutation.InstanceUpdates,
                    () =>
                        ApplyVersionedMutation(
                            instanceGuid,
                            instanceInternalId,
                            mutation,
                            mutationLastChanged,
                            mutationLastChangedBy,
                            instanceLockHeld: true,
                            cancellationToken
                        )
                );
            }
            else
            {
                producedVersions = await ApplyVersionedMutation(
                    instanceGuid,
                    instanceInternalId,
                    mutation,
                    mutationLastChanged,
                    mutationLastChangedBy,
                    instanceLockHeld: false,
                    cancellationToken
                );
            }

            result = await BuildMutationResult(
                replayed: false,
                instanceGuid,
                GetCreatedDataElementIds(mutation),
                producedVersions,
                cancellationToken
            );
        }
        catch (Exception ex)
        {
            if (idempotencyRecordPath is not null && File.Exists(idempotencyRecordPath))
            {
                File.Delete(idempotencyRecordPath);
            }

            _logger.LogError(
                ex,
                "Failed to apply aggregate mutation for instance {InstanceGuid}.",
                instanceGuid
            );
            throw;
        }
        finally
        {
            idempotencyKeyLock?.Dispose();
        }

        return result;
    }

    private static bool HasProcessUpdate(InstanceMutationCommit mutation) =>
        mutation.InstanceUpdateProperties?.Contains(nameof(Instance.Process)) == true;

    private static bool HasInstanceUpdate(InstanceMutationCommit mutation) =>
        mutation.InstanceUpdateProperties?.Count > 0;

    private static bool HasStoredInstanceUpdate(InstanceMutationCommit mutation) =>
        HasInstanceUpdate(mutation)
        || GetAllCreateDataElements(mutation).Count > 0
        || mutation.UpdateDataElements?.Count > 0
        || mutation.DeleteDataElements?.Count > 0
        || HasExplicitMutationStamp(mutation);

    private static bool HasExplicitMutationStamp(InstanceMutationCommit mutation) =>
        mutation.LastChanged is not null
        || mutation.LastChangedBy is not null
        || mutation.InstanceUpdates?.LastChangedBy is not null;

    private async Task EnsureIdleProcessStatusWithoutVersionFence(
        Guid instanceGuid,
        InstanceMutationCommit mutation,
        bool instanceLockHeld,
        CancellationToken cancellationToken
    )
    {
        if (
            mutation.ExpectedInstanceVersion is not null
            || mutation.ExpectedProcessStateVersion is not null
        )
        {
            return;
        }

        (Instance current, _) = instanceLockHeld
            ? await _localInstanceRepository.GetOneWithoutLock(
                instanceGuid,
                false,
                cancellationToken
            )
            : await _instanceRepository.GetOne(instanceGuid, false, cancellationToken);

        ProcessStatus currentProcessStatus = current?.Process?.Status ?? ProcessStatus.Idle;
        if (currentProcessStatus != ProcessStatus.Idle)
        {
            throw new ProcessStatusConflictException(currentProcessStatus);
        }
    }

    private async Task<InstanceVersionResult> ApplyVersionedMutation(
        Guid instanceGuid,
        long instanceInternalId,
        InstanceMutationCommit mutation,
        DateTime mutationLastChanged,
        string mutationLastChangedBy,
        bool instanceLockHeld,
        CancellationToken cancellationToken
    )
    {
        return await InstanceVersionMetadataStore.Mutate(
            _localPlatformSettings,
            instanceGuid,
            mutation.ExpectedInstanceVersion,
            mutation.ExpectedProcessStateVersion,
            bumpInstanceVersion: true,
            bumpProcessStateVersion: HasProcessUpdate(mutation),
            async () =>
            {
                await ApplyMutationUnderVersionLock(
                    instanceGuid,
                    instanceInternalId,
                    mutation,
                    mutationLastChanged,
                    mutationLastChangedBy,
                    instanceLockHeld,
                    cancellationToken
                );
            },
            cancellationToken
        );
    }

    private async Task ApplyMutationUnderVersionLock(
        Guid instanceGuid,
        long instanceInternalId,
        InstanceMutationCommit mutation,
        DateTime mutationLastChanged,
        string mutationLastChangedBy,
        bool instanceLockHeld,
        CancellationToken cancellationToken
    )
    {
        await EnsureIdleProcessStatusWithoutVersionFence(
            instanceGuid,
            mutation,
            instanceLockHeld,
            cancellationToken
        );

        MutationSnapshot snapshot = CreateMutationSnapshot(instanceGuid, mutation.InstanceUpdates);

        try
        {
            foreach (DataElement dataElement in GetAllCreateDataElements(mutation))
            {
                StampDataElement(dataElement, mutationLastChanged, mutationLastChangedBy);
                await _localDataRepository.CreateWithoutVersionBump(
                    dataElement,
                    instanceInternalId,
                    cancellationToken
                );
            }

            foreach (InstanceMutationDataElementUpdate update in mutation.UpdateDataElements ?? [])
            {
                if (update.Properties.ContainsKey("/currentBlobVersion"))
                {
                    StampDataElementUpdate(
                        update.Properties,
                        mutationLastChanged,
                        mutationLastChangedBy
                    );
                }
                await _localDataRepository.UpdateWithoutVersionBump(
                    instanceGuid,
                    update.DataElementId,
                    update.Properties,
                    new DataElementUpdateContext
                    {
                        ExpectedCurrentBlobVersion = update.ExpectedCurrentBlobVersion,
                        IgnoreLock = update.IgnoreLock,
                    },
                    cancellationToken
                );
            }

            foreach (InstanceMutationDataElementDelete delete in mutation.DeleteDataElements ?? [])
            {
                DataElement dataElement = delete.DataElement;
                if (!delete.IgnoreLock && dataElement.Locked)
                {
                    throw new RepositoryException(
                        $"Data element {dataElement.Id} is locked and cannot be updated or deleted.",
                        HttpStatusCode.Conflict
                    );
                }

                await _localDataRepository.DeleteWithoutVersionBump(dataElement, cancellationToken);
            }

            Instance instanceUpdates = await BuildFullInstanceUpdates(
                instanceGuid,
                mutation,
                mutationLastChanged,
                mutationLastChangedBy,
                instanceLockHeld,
                cancellationToken
            );

            await ApplyInstanceUpdates(
                instanceUpdates,
                mutation,
                mutation.InstanceUpdateProperties ?? [],
                instanceLockHeld,
                cancellationToken
            );

            if (_instanceEventRepository is not null && mutation.InstanceEvents?.Count > 0)
            {
                foreach (InstanceEvent instanceEvent in mutation.InstanceEvents)
                {
                    instanceEvent.Id ??= Guid.NewGuid();
                    instanceEvent.InstanceId ??= instanceUpdates.Id;
                    await _instanceEventRepository.InsertInstanceEvent(
                        instanceEvent,
                        instanceUpdates
                    );
                }
            }
        }
        catch
        {
            RestoreSnapshot(snapshot);
            throw;
        }
        finally
        {
            DeleteSnapshot(snapshot);
        }
    }

    private async Task ApplyInstanceUpdates(
        Instance instanceUpdates,
        InstanceMutationCommit mutation,
        IReadOnlyList<string> updateProperties,
        bool instanceLockHeld,
        CancellationToken cancellationToken
    )
    {
        bool shouldWriteInstanceMetadata = HasStoredInstanceUpdate(mutation);
        if (updateProperties.Count == 0 && !shouldWriteInstanceMetadata)
        {
            return;
        }

        if (!instanceLockHeld)
        {
            throw new InvalidOperationException(
                "Aggregate instance updates require the instance file lock before the version lock."
            );
        }

        ApplyReadStatusTransitions(instanceUpdates, GetAllCreateDataElements(mutation));

        await _localInstanceRepository.UpdateWithoutVersionBumpUnderExistingLock(
            instanceUpdates,
            [.. updateProperties],
            cancellationToken
        );
    }

    private static void ApplyReadStatusTransitions(
        Instance instance,
        IReadOnlyList<DataElement> createdDataElements
    )
    {
        if (instance.Status?.ReadStatus != ReadStatus.Read)
        {
            return;
        }

        if (createdDataElements.Any(dataElement => !dataElement.IsRead))
        {
            instance.Status.ReadStatus = ReadStatus.UpdatedSinceLastReview;
        }
        else if (instance.Data is null || !instance.Data.Any(dataElement => dataElement.IsRead))
        {
            instance.Status.ReadStatus = ReadStatus.Unread;
        }
    }

    private async Task<Instance> BuildFullInstanceUpdates(
        Guid instanceGuid,
        InstanceMutationCommit mutation,
        DateTime mutationLastChanged,
        string mutationLastChangedBy,
        bool instanceLockHeld,
        CancellationToken cancellationToken
    )
    {
        bool shouldWriteInstanceMetadata = HasStoredInstanceUpdate(mutation);
        if (
            (
                mutation.InstanceUpdateProperties is null
                || mutation.InstanceUpdateProperties.Count == 0
            ) && !shouldWriteInstanceMetadata
        )
        {
            return mutation.InstanceUpdates;
        }

        (Instance existingInstance, _) = instanceLockHeld
            ? await _localInstanceRepository.GetOneWithoutLock(
                instanceGuid,
                false,
                cancellationToken
            )
            : await _instanceRepository.GetOne(instanceGuid, false, cancellationToken);
        if (existingInstance is null)
        {
            throw new RepositoryException(
                $"Instance {instanceGuid} was not found.",
                HttpStatusCode.NotFound
            );
        }
        existingInstance.Data = await _localDataRepository.ReadAll(
            instanceGuid,
            cancellationToken
        );

        IReadOnlyList<string> updateProperties = mutation.InstanceUpdateProperties ?? [];
        if (updateProperties.Contains(nameof(Instance.PresentationTexts)))
        {
            existingInstance.PresentationTexts = ApplyStringDictionaryPatch(
                existingInstance.PresentationTexts,
                mutation.InstanceUpdates.PresentationTexts
            );
        }

        if (updateProperties.Contains(nameof(Instance.DataValues)))
        {
            existingInstance.DataValues = ApplyStringDictionaryPatch(
                existingInstance.DataValues,
                mutation.InstanceUpdates.DataValues
            );
        }

        if (updateProperties.Contains(nameof(Instance.Process)))
        {
            existingInstance.Process = mutation.ProcessState ?? mutation.InstanceUpdates.Process;
        }

        if (updateProperties.Contains(nameof(Instance.CompleteConfirmations)))
        {
            if (mutation.InstanceUpdates.CompleteConfirmations is { } incomingConfirmations)
            {
                existingInstance.CompleteConfirmations ??= [];

                // The caller decides to confirm from a snapshot read before the instance was locked,
                // so a stakeholder that has confirmed since must not be appended a second time. This
                // runs under that lock, as mergeinstanceupdate does in production storage.
                foreach (CompleteConfirmation incoming in incomingConfirmations)
                {
                    if (
                        !existingInstance.CompleteConfirmations.Exists(existing =>
                            existing.StakeholderId == incoming.StakeholderId
                        )
                    )
                    {
                        existingInstance.CompleteConfirmations.Add(incoming);
                    }
                }
            }
        }

        if (updateProperties.Contains(nameof(Instance.Status)))
        {
            existingInstance.Status = ApplyStatusPatch(
                existingInstance.Status,
                mutation.InstanceUpdates.Status,
                updateProperties
            );
        }

        if (updateProperties.Contains(nameof(InstanceStatus.Substatus)))
        {
            existingInstance.Status ??= new InstanceStatus();
            existingInstance.Status.Substatus = mutation.InstanceUpdates.Status?.Substatus;
        }

        if (shouldWriteInstanceMetadata)
        {
            existingInstance.LastChanged = mutationLastChanged;
            existingInstance.LastChangedBy = mutationLastChangedBy;
        }

        return existingInstance;
    }

    private static InstanceStatus ApplyStatusPatch(
        InstanceStatus current,
        InstanceStatus patch,
        IReadOnlyCollection<string> updateProperties
    )
    {
        current ??= new InstanceStatus();
        if (patch is null)
        {
            return current;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.IsArchived)))
        {
            current.IsArchived = patch.IsArchived;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.Archived)))
        {
            current.Archived = patch.Archived;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.IsSoftDeleted)))
        {
            current.IsSoftDeleted = patch.IsSoftDeleted;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.SoftDeleted)))
        {
            current.SoftDeleted = patch.SoftDeleted;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.IsHardDeleted)))
        {
            current.IsHardDeleted = patch.IsHardDeleted;
        }

        if (updateProperties.Contains(nameof(InstanceStatus.HardDeleted)))
        {
            current.HardDeleted = patch.HardDeleted;
        }

        return current;
    }

    private static (DateTime LastChanged, string LastChangedBy) GetMutationStamp(
        InstanceMutationCommit mutation
    ) =>
        (
            NormalizePayloadTimestamp(mutation.LastChanged ?? DateTime.UtcNow),
            mutation.LastChangedBy ?? mutation.InstanceUpdates?.LastChangedBy
        );

    private static void NormalizeMutationPayload(InstanceMutationCommit mutation)
    {
        foreach (DataElement dataElement in GetAllCreateDataElements(mutation))
        {
            if (dataElement.Created is { } created)
            {
                dataElement.Created = NormalizePayloadTimestamp(created);
            }

            NormalizeDeleteStatus(dataElement.DeleteStatus);
        }

        foreach (InstanceMutationDataElementUpdate update in mutation.UpdateDataElements ?? [])
        {
            if (update.Properties.TryGetValue("/deleteStatus", out object deleteStatus))
            {
                NormalizeDeleteStatus(deleteStatus as DeleteStatus);
            }
        }

        NormalizeInstanceUpdates(mutation);

        foreach (InstanceEvent instanceEvent in mutation.InstanceEvents ?? [])
        {
            if (instanceEvent.Created is { } created)
            {
                instanceEvent.Created = NormalizePayloadTimestamp(created);
            }

            NormalizeProcessState(instanceEvent.ProcessInfo);
        }
    }

    private static void NormalizeInstanceUpdates(InstanceMutationCommit mutation)
    {
        Instance instance = mutation.InstanceUpdates;
        if (instance is null)
        {
            return;
        }

        IReadOnlyList<string> updateProperties = mutation.InstanceUpdateProperties ?? [];

        if (updateProperties.Contains(nameof(Instance.Created)) && instance.Created is { } created)
        {
            instance.Created = NormalizePayloadTimestamp(created);
        }

        if (
            updateProperties.Contains(nameof(Instance.DueBefore))
            && instance.DueBefore is { } dueBefore
        )
        {
            instance.DueBefore = NormalizePayloadTimestamp(dueBefore);
        }

        if (
            updateProperties.Contains(nameof(Instance.VisibleAfter))
            && instance.VisibleAfter is { } visibleAfter
        )
        {
            instance.VisibleAfter = NormalizePayloadTimestamp(visibleAfter);
        }

        if (updateProperties.Contains(nameof(Instance.Status)) && instance.Status is { } status)
        {
            if (status.Archived is { } archived)
            {
                status.Archived = NormalizePayloadTimestamp(archived);
            }

            if (status.SoftDeleted is { } softDeleted)
            {
                status.SoftDeleted = NormalizePayloadTimestamp(softDeleted);
            }

            if (status.HardDeleted is { } hardDeleted)
            {
                status.HardDeleted = NormalizePayloadTimestamp(hardDeleted);
            }
        }

        if (updateProperties.Contains(nameof(Instance.Process)))
        {
            NormalizeProcessState(mutation.ProcessState ?? instance.Process);
        }

        if (
            updateProperties.Contains(nameof(Instance.CompleteConfirmations))
            && instance.CompleteConfirmations is not null
        )
        {
            foreach (CompleteConfirmation confirmation in instance.CompleteConfirmations)
            {
                confirmation.ConfirmedOn = NormalizePayloadTimestamp(confirmation.ConfirmedOn);
            }
        }
    }

    private static void NormalizeProcessState(ProcessState process)
    {
        if (process?.Started is { } started)
        {
            process.Started = NormalizePayloadTimestamp(started);
        }

        if (process?.Ended is { } ended)
        {
            process.Ended = NormalizePayloadTimestamp(ended);
        }

        if (process?.CurrentTask?.Started is { } currentTaskStarted)
        {
            process.CurrentTask.Started = NormalizePayloadTimestamp(currentTaskStarted);
        }

        if (process?.CurrentTask?.Ended is { } currentTaskEnded)
        {
            process.CurrentTask.Ended = NormalizePayloadTimestamp(currentTaskEnded);
        }
    }

    private static void NormalizeDeleteStatus(DeleteStatus deleteStatus)
    {
        if (deleteStatus?.HardDeleted is { } hardDeleted)
        {
            deleteStatus.HardDeleted = NormalizePayloadTimestamp(hardDeleted);
        }
    }

    internal static DateTime NormalizePayloadTimestamp(DateTime value)
    {
        DateTime utc = value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };

        return new DateTime(
            (utc.Ticks / TimeSpan.TicksPerMicrosecond) * TimeSpan.TicksPerMicrosecond,
            DateTimeKind.Utc
        );
    }

    private static void StampDataElement(
        DataElement dataElement,
        DateTime lastChanged,
        string lastChangedBy
    )
    {
        dataElement.LastChanged = lastChanged;
        dataElement.LastChangedBy = lastChangedBy;
    }

    private static void StampDataElementUpdate(
        Dictionary<string, object> propertyList,
        DateTime lastChanged,
        string lastChangedBy
    )
    {
        propertyList["/lastChanged"] = lastChanged;
        propertyList["/lastChangedBy"] = lastChangedBy;
    }

    private static Dictionary<string, string> ApplyStringDictionaryPatch(
        Dictionary<string, string> current,
        Dictionary<string, string> patch
    )
    {
        current ??= [];

        foreach (KeyValuePair<string, string> entry in patch ?? [])
        {
            if (string.IsNullOrEmpty(entry.Value))
            {
                current.Remove(entry.Key);
            }
            else
            {
                current[entry.Key] = entry.Value;
            }
        }

        return current;
    }

    private static IReadOnlyList<string> GetCreatedDataElementIds(
        InstanceMutationCommit mutation
    ) => [.. (mutation.CreateDataElements ?? []).Select(dataElement => dataElement.Id)];

    // An unlisted create, such as a sign document, is left out of the ids that callers match to their creates.
    private static IReadOnlyList<DataElement> GetAllCreateDataElements(
        InstanceMutationCommit mutation
    ) => [.. mutation.CreateDataElements ?? [], .. mutation.UnlistedCreateDataElements ?? []];

    private string GetInstancePath(Instance instance) =>
        Path.Combine(GetInstanceFolder() + instance.Id.Replace("/", "_") + ".json");

    private string GetInstanceFolder() =>
        _localPlatformSettings.LocalTestingStorageBasePath
        + _localPlatformSettings.DocumentDbFolder
        + _localPlatformSettings.InstanceCollectionFolder;

    private string GetDataForInstanceFolder(string instanceId) =>
        Path.Combine(GetDataCollectionFolder() + instanceId.Replace("/", "_") + "/");

    private string GetDataCollectionFolder() =>
        _localPlatformSettings.LocalTestingStorageBasePath
        + _localPlatformSettings.DocumentDbFolder
        + _localPlatformSettings.DataCollectionFolder;

    private string GetInstanceEventFolder() =>
        _localPlatformSettings.LocalTestingStorageBasePath
        + _localPlatformSettings.DocumentDbFolder
        + _localPlatformSettings.InstanceEventsCollectionFolder;

    private async Task<InstanceMutationApplyResult> TryReplayIdempotentMutation(
        Guid instanceGuid,
        InstanceVersionResult currentVersions,
        int previousInstanceVersion,
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        InstanceMutationIdempotencyRecord record = await ReadIdempotencyRecord(
            idempotencyKey,
            cancellationToken
        );
        if (record is null)
        {
            await ThrowIfInstanceNotFound(instanceGuid, cancellationToken);
            throw new InstanceVersionMismatchException(
                currentVersions.InstanceVersion,
                currentVersions.ProcessStateVersion
            );
        }

        if (record.InstanceGuid != instanceGuid)
        {
            await ThrowIfInstanceNotFound(instanceGuid, cancellationToken);
            throw new RepositoryException(
                "Idempotency key was already used for another instance.",
                HttpStatusCode.Conflict
            );
        }

        if (
            record.PreviousInstanceVersion != previousInstanceVersion
            || currentVersions.InstanceVersion > record.ProducedInstanceVersion
            || currentVersions.InstanceVersion != record.ProducedInstanceVersion
        )
        {
            await ThrowIfInstanceNotFound(instanceGuid, cancellationToken);
            throw new InstanceVersionMismatchException(
                currentVersions.InstanceVersion,
                currentVersions.ProcessStateVersion
            );
        }

        return await BuildMutationResult(
            replayed: true,
            instanceGuid,
            record.CreatedDataElementIds ?? [],
            currentVersions,
            cancellationToken
        );
    }

    private async Task<InstanceMutationApplyResult> BuildMutationResult(
        bool replayed,
        Guid instanceGuid,
        IReadOnlyList<string> createdDataElementIds,
        InstanceVersionResult versions,
        CancellationToken cancellationToken
    )
    {
        (Instance instance, _) = await _instanceRepository.GetOne(
            instanceGuid,
            true,
            cancellationToken
        );
        if (instance is null)
        {
            throw new RepositoryException(
                $"Instance {instanceGuid} was not found.",
                HttpStatusCode.NotFound
            );
        }

        return replayed
            ? InstanceMutationApplyResult.ReplayWithCreatedDataElementIds(
                createdDataElementIds,
                instance,
                versions
            )
            : new InstanceMutationApplyResult(false, createdDataElementIds, instance, versions);
    }

    private async Task ThrowIfInstanceNotFound(
        Guid instanceGuid,
        CancellationToken cancellationToken
    )
    {
        (Instance instance, _) = await _instanceRepository.GetOne(
            instanceGuid,
            false,
            cancellationToken
        );
        if (instance is null)
        {
            throw new RepositoryException(
                $"Instance {instanceGuid} was not found.",
                HttpStatusCode.NotFound
            );
        }
    }

    private async Task<InstanceMutationIdempotencyRecord> ReadIdempotencyRecord(
        string idempotencyKey,
        CancellationToken cancellationToken
    )
    {
        string path = GetIdempotencyRecordPath(idempotencyKey);
        if (!File.Exists(path))
        {
            return null;
        }

        string content = await File.ReadAllTextAsync(path, cancellationToken);
        return JsonConvert.DeserializeObject<InstanceMutationIdempotencyRecord>(content);
    }

    private async Task<(bool Inserted, string Path)> TryWriteIdempotencyRecord(
        string idempotencyKey,
        InstanceMutationIdempotencyRecord record,
        CancellationToken cancellationToken
    )
    {
        string path = GetIdempotencyRecordPath(idempotencyKey);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        try
        {
            await using FileStream stream = new(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None
            );
            await using StreamWriter writer = new(stream);
            await writer.WriteAsync(
                JsonConvert.SerializeObject(record).AsMemory(),
                cancellationToken
            );
            return (true, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            return (false, path);
        }
    }

    private string GetIdempotencyRecordPath(string idempotencyKey)
    {
        string keyHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(idempotencyKey))
        );
        return Path.Combine(GetMutationIdempotencyFolder(), $"{keyHash}.json");
    }

    private string GetMutationIdempotencyFolder() =>
        Path.Combine(
            _localPlatformSettings.LocalTestingStorageBasePath
                + _localPlatformSettings.DocumentDbFolder,
            ".mutationidempotency"
        );

    private MutationSnapshot CreateMutationSnapshot(Guid instanceGuid, Instance instanceUpdates)
    {
        string instancePath = GetInstancePath(instanceUpdates);
        string dataFolder = GetDataForInstanceFolder(instanceGuid.ToString());
        string instanceEventFolder = GetInstanceEventFolder();
        string snapshotRoot = Path.Combine(
            Path.GetTempPath(),
            $"localtest-aggregate-{Guid.NewGuid()}"
        );
        string snapshotInstancePath = Path.Combine(snapshotRoot, "instance.json");
        string snapshotDataFolder = Path.Combine(snapshotRoot, "data");
        string snapshotInstanceEventFolder = Path.Combine(snapshotRoot, "instanceevents");
        bool hadInstanceFile = File.Exists(instancePath);
        bool hadDataFolder = Directory.Exists(dataFolder);
        bool hadInstanceEventFolder = Directory.Exists(instanceEventFolder);

        Directory.CreateDirectory(snapshotRoot);
        if (hadInstanceFile)
        {
            File.Copy(instancePath, snapshotInstancePath);
        }

        if (hadDataFolder)
        {
            CopyDirectory(dataFolder, snapshotDataFolder);
        }

        if (hadInstanceEventFolder)
        {
            CopyInstanceEvents(instanceEventFolder, snapshotInstanceEventFolder, instanceGuid);
        }

        return new MutationSnapshot(
            snapshotRoot,
            instanceGuid,
            instancePath,
            dataFolder,
            instanceEventFolder,
            snapshotInstancePath,
            snapshotDataFolder,
            snapshotInstanceEventFolder,
            hadInstanceFile,
            hadDataFolder,
            hadInstanceEventFolder
        );
    }

    private static void RestoreSnapshot(MutationSnapshot snapshot) =>
        RestoreSnapshot(
            snapshot.InstanceGuid,
            snapshot.InstancePath,
            snapshot.DataFolder,
            snapshot.SnapshotInstancePath,
            snapshot.SnapshotDataFolder,
            snapshot.InstanceEventFolder,
            snapshot.SnapshotInstanceEventFolder,
            snapshot.HadInstanceFile,
            snapshot.HadDataFolder,
            snapshot.HadInstanceEventFolder
        );

    private static void DeleteSnapshot(MutationSnapshot snapshot)
    {
        if (Directory.Exists(snapshot.SnapshotRoot))
        {
            Directory.Delete(snapshot.SnapshotRoot, true);
        }
    }

    private static void RestoreSnapshot(
        Guid instanceGuid,
        string instancePath,
        string dataFolder,
        string snapshotInstancePath,
        string snapshotDataFolder,
        string instanceEventFolder,
        string snapshotInstanceEventFolder,
        bool hadInstanceFile,
        bool hadDataFolder,
        bool hadInstanceEventFolder
    )
    {
        if (hadInstanceFile)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(instancePath)!);
            File.Copy(snapshotInstancePath, instancePath, overwrite: true);
        }
        else if (File.Exists(instancePath))
        {
            File.Delete(instancePath);
        }

        if (Directory.Exists(dataFolder))
        {
            Directory.Delete(dataFolder, true);
        }

        if (hadDataFolder)
        {
            CopyDirectory(snapshotDataFolder, dataFolder);
        }

        if (Directory.Exists(instanceEventFolder))
        {
            foreach (
                string file in Directory.GetFiles(
                    instanceEventFolder,
                    InstanceEventSearchPattern(instanceGuid)
                )
            )
            {
                File.Delete(file);
            }
        }

        if (hadInstanceEventFolder)
        {
            CopyInstanceEvents(snapshotInstanceEventFolder, instanceEventFolder, instanceGuid);
        }
    }

    /// <summary>
    /// Copies one instance's events, which is all a mutation may add to them. The events collection is one
    /// flat folder shared by every instance, so the copy is scoped by file name rather than taking the
    /// folder wholesale: another instance's event written while this one is being snapshotted would
    /// otherwise make the copy fail on a file that appeared after the listing.
    /// </summary>
    private static void CopyInstanceEvents(string source, string destination, Guid instanceGuid)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.GetFiles(source, InstanceEventSearchPattern(instanceGuid)))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: true);
        }
    }

    /// <summary>
    /// Matches the <c>{instanceOwnerPartyId}_{instanceGuid}_{eventId}.json</c> names
    /// <see cref="InstanceEventRepository"/> writes.
    /// </summary>
    private static string InstanceEventSearchPattern(Guid instanceGuid) => $"*_{instanceGuid}_*.json";

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (
            string directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories)
        )
        {
            Directory.CreateDirectory(
                Path.Combine(destination, Path.GetRelativePath(source, directory))
            );
        }

        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(
                file,
                Path.Combine(destination, Path.GetRelativePath(source, file)),
                overwrite: true
            );
        }
    }

    // Storage removes expired prepared mutations with its scheduled cleanup. LocalTest has none, so a prepare removes
    // them.
    private void DeleteExpiredPrepared()
    {
        string folder = GetPreparedFolder();
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (string path in Directory.GetFiles(folder, "*.json"))
        {
            try
            {
                StoredPreparedMutation stored = JsonConvert.DeserializeObject<StoredPreparedMutation>(
                    File.ReadAllText(path)
                );
                if (stored?.Prepared is null || stored.Prepared.Expires <= DateTime.UtcNow)
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException)
            {
                _logger.LogWarning(exception, "Could not sweep the prepared mutation {Path}.", path);
            }
        }
    }

    private static string SerializePrepared(PreparedInstanceMutation prepared) =>
        JsonConvert.SerializeObject(new StoredPreparedMutation(PreparedPlanFormat, prepared));

    private static Dictionary<string, object> RestorePropertyTypes(Dictionary<string, object> properties)
    {
        Dictionary<string, object> restored = new(StringComparer.Ordinal);
        foreach ((string name, object value) in properties)
        {
            restored[name] =
                value is not null && _updatePropertyTypes.TryGetValue(name, out Type type)
                    ? Newtonsoft.Json.Linq.JToken.FromObject(value).ToObject(type)
                    : value;
        }

        return restored;
    }

    private string GetPreparedPath(Guid preparedMutationId) =>
        Path.Combine(GetPreparedFolder(), $"{preparedMutationId}.json");

    private string GetPreparedFolder() =>
        Path.Combine(
            _localPlatformSettings.LocalTestingStorageBasePath
                + _localPlatformSettings.DocumentDbFolder,
            ".preparedmutations"
        );

    private sealed record StoredPreparedMutation(int Format, PreparedInstanceMutation Prepared);

    private sealed record InstanceMutationIdempotencyRecord(
        Guid InstanceGuid,
        int PreviousInstanceVersion,
        int ProducedInstanceVersion,
        IReadOnlyList<string> CreatedDataElementIds
    );

    private sealed record MutationSnapshot(
        string SnapshotRoot,
        Guid InstanceGuid,
        string InstancePath,
        string DataFolder,
        string InstanceEventFolder,
        string SnapshotInstancePath,
        string SnapshotDataFolder,
        string SnapshotInstanceEventFolder,
        bool HadInstanceFile,
        bool HadDataFolder,
        bool HadInstanceEventFolder
    );
}
