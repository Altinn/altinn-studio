#nullable disable

using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Models;

namespace Altinn.Platform.Storage.Repository;

/// <summary>
/// Commits a batch of Storage-visible mutations for one instance.
/// </summary>
public interface IInstanceMutationRepository
{
    /// <summary>
    /// Finds the mutation that Storage committed with this idempotency key, and returns its stored result.
    /// </summary>
    /// <param name="snapshot">The instance that the caller read. If the snapshot is older than the mutation,
    /// the method reads the instance again.</param>
    /// <param name="expectedInstanceVersion">The instance version from
    /// <c>If-Instance-Version-Match</c>.</param>
    /// <param name="idempotencyKey">The idempotency key.</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The stored result, or null if no mutation is committed with this key.</returns>
    /// <exception cref="IdempotencyKeyInstanceMismatchException">The key is for a different instance.</exception>
    /// <exception cref="InstanceNotFoundException">The instance is not found.</exception>
    /// <exception cref="InstanceVersionMismatchException">The mutation did not start at the expected version,
    /// or the instance version is not the version that the mutation produced.</exception>
    Task<InstanceMutationApplyResult> FindCommittedMutation(
        InstanceInternal snapshot,
        int expectedInstanceVersion,
        Guid idempotencyKey,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes aggregate mutation idempotency records created before the supplied timestamp.
    /// </summary>
    Task<int> DeleteIdempotencyRecordsCreatedBefore(
        DateTime createdBeforeUtc,
        int batchSize = 10_000,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Applies the mutations in one database transaction.
    /// </summary>
    Task<InstanceMutationApplyResult> Apply(
        Guid instanceGuid,
        long instanceInternalId,
        InstanceMutationCommit mutation,
        CancellationToken cancellationToken = default
    );
}
