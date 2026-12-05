#nullable disable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.Platform.Storage.Repository;

public interface IInstanceMutationRepository
{
    /// <summary>
    /// Admits a replay when an idempotent aggregate mutation has already been committed under the key.
    /// Returns the replayed result, null when no mutation is committed under the key, or throws when
    /// the mutation under the key belongs to another instance or another expected version, or the
    /// instance has moved past the version that mutation produced or no longer exists.
    /// </summary>
    Task<InstanceMutationApplyResult> TryReplayAdmission(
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
}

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
    string CallerResult = null
);

public sealed record InstanceMutationApplyResult(
    bool Replayed,
    IReadOnlyList<string> CreatedDataElementIds,
    Instance Instance,
    InstanceVersionResult Versions,
    string CallerResult
)
{
    public static InstanceMutationApplyResult ReplayWithCreatedDataElementIds(
        IReadOnlyList<string> createdDataElementIds,
        Instance instance,
        InstanceVersionResult versions,
        string callerResult
    ) => new(true, createdDataElementIds, instance, versions, callerResult);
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
