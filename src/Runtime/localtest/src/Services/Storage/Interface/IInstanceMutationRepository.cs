#nullable disable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;

namespace Altinn.Platform.Storage.Repository;

public interface IInstanceMutationRepository
{
    /// <summary>
    /// Admits a replay when an idempotent aggregate mutation has already been committed.
    /// Returns the replayed result with an instance snapshot, or throws when replay cannot be admitted.
    /// </summary>
    Task<InstanceMutationApplyResult> TryReplayAdmission(
        Guid instanceGuid,
        int expectedInstanceVersion,
        int currentInstanceVersion,
        int currentProcessStateVersion,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Finds the mutation that was committed with this idempotency key, and returns its result.
    /// </summary>
    /// <returns>The stored result, or null if no mutation is committed with this key.</returns>
    /// <exception cref="InstanceVersionMismatchException">The mutation did not start at the expected version, or the
    /// instance version is not the version that the mutation produced.</exception>
    Task<InstanceMutationApplyResult> FindCommittedMutation(
        Guid instanceGuid,
        int expectedInstanceVersion,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    );

    Task<InstanceMutationApplyResult> Apply(
        Guid instanceGuid,
        long instanceInternalId,
        InstanceMutationCommit mutation,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Checks the data element writes, instance updates and events of <paramref name="mutation"/> as <see cref="Apply"/>
    /// would apply them, without applying them, and stores them as a prepared mutation for a later commit at the
    /// mutation's expected versions. Nothing becomes visible on the instance.
    /// </summary>
    /// <returns>The instance as the commit would leave it, and the ids of the mutation's listed creates.</returns>
    Task<InstanceMutationApplyResult> Prepare(
        Guid instanceGuid,
        long instanceInternalId,
        Guid preparedMutationId,
        string preparedBy,
        DateTime expires,
        InstanceMutationCommit mutation,
        IReadOnlyList<PreparedFileScan> fileScans,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Reads a prepared mutation of the instance, expired or not.
    /// </summary>
    /// <returns>The prepared mutation, or null when the instance has none with the id, or has one stored in another
    /// plan format.</returns>
    Task<PreparedInstanceMutation> ReadPrepared(
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes a prepared mutation of the instance, if it has one with the id.
    /// </summary>
    Task DeletePrepared(
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Applies <paramref name="prepared"/>'s plan, with <paramref name="claimedProcess"/> as the instance's process when
    /// it is not null, at the versions the plan was prepared at, as <see cref="Apply"/> does, and removes the prepared
    /// mutation. The writes are recorded as the preparer's.
    /// </summary>
    /// <exception cref="PreparedInstanceMutationNotFoundException">The prepared mutation is gone.</exception>
    /// <exception cref="PreparedInstanceMutationExpiredException">The prepared mutation has expired.</exception>
    Task<InstanceMutationApplyResult> CommitPrepared(
        Instance instance,
        long instanceInternalId,
        PreparedInstanceMutation prepared,
        ProcessState claimedProcess,
        string idempotencyKey,
        CancellationToken cancellationToken = default
    );
}

/// <summary>
/// Internal aggregate mutation prepared by the controller after blob staging. <c>UnlistedCreateDataElements</c> are
/// created as <c>CreateDataElements</c> are, but left out of the created data element ids that the mutation returns
/// and replays, such as a sign document.
/// </summary>
public sealed record InstanceMutationCommit(
    IReadOnlyList<DataElement> CreateDataElements,
    IReadOnlyList<InstanceMutationDataElementUpdate> UpdateDataElements,
    IReadOnlyList<InstanceMutationDataElementDelete> DeleteDataElements,
    Instance InstanceUpdates,
    IReadOnlyList<string> InstanceUpdateProperties,
    int? ExpectedInstanceVersion,
    int? ExpectedProcessStateVersion,
    ProcessState ProcessState = null,
    IReadOnlyList<InstanceEvent> InstanceEvents = null,
    string IdempotencyKey = null,
    DateTime? LastChanged = null,
    string LastChangedBy = null,
    IReadOnlyList<DataElement> UnlistedCreateDataElements = null
);

public sealed record InstanceMutationApplyResult(
    bool Replayed,
    IReadOnlyList<string> CreatedDataElementIds,
    Instance Instance,
    InstanceVersionResult Versions
)
{
    public static InstanceMutationApplyResult ReplayWithCreatedDataElementIds(
        IReadOnlyList<string> createdDataElementIds,
        Instance instance,
        InstanceVersionResult versions
    ) => new(true, createdDataElementIds, instance, versions);
}

public sealed record InstanceMutationDataElementUpdate(
    Guid DataElementId,
    Dictionary<string, object> Properties,
    string ExpectedCurrentBlobVersion,
    bool IgnoreLock
);

public sealed record InstanceMutationDataElementDelete(
    DataElement DataElement,
    bool IgnoreLock
);
