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
    /// Finds the mutation that Storage committed with this idempotency key, and returns its stored result.
    /// </summary>
    /// <param name="instanceGuid">The instance. Its versions and the instance are read again under the
    /// repository's locks, since Localtest cannot read them with the instance in one read.</param>
    /// <param name="expectedInstanceVersion">The instance version from
    /// <c>If-Instance-Version-Match</c>.</param>
    /// <param name="idempotencyKey">The idempotency key.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The stored result, or null if no mutation is committed with this key.</returns>
    /// <exception cref="RepositoryException">The key is for a different instance (409), or the instance is
    /// not found (404).</exception>
    /// <exception cref="InstanceVersionMismatchException">The mutation did not start at the expected version,
    /// or the instance version is not the version that the mutation produced.</exception>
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
);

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
