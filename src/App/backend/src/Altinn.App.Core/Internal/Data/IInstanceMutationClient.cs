using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Storage;

namespace Altinn.App.Core.Internal.Data;

internal interface IInstanceMutationClient
{
    Task<InstanceMutationWithStorageMetadata> CommitInstanceMutationWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationRequest mutation,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
        StorageAuthenticationMethod? authenticationMethod = null,
        StorageWritePreconditions? preconditions = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Prepares data writes, and a sign, under the token of <paramref name="authenticationMethod"/>. Storage keeps the
    /// prepared mutation for a short while, and nobody sees it until the app commits it.
    /// </summary>
    Task<PreparedInstanceMutation> PrepareInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationPrepareRequest prepare,
        IReadOnlyDictionary<string, StorageInstanceMutationContent> contentParts,
        StorageAuthenticationMethod authenticationMethod,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Discards a prepared mutation as the app that owns the instance, whoever prepared it. Discarding one that is
    /// gone, as after a commit or its expiry, succeeds.
    /// </summary>
    Task DiscardPreparedInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        Guid preparedMutationId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Commits a prepared mutation as the app that owns the instance. Only a 200 has committed it: any other answer
    /// throws, and a missing or expired prepared mutation throws <see cref="StoragePreparedMutationGoneException"/>.
    /// </summary>
    Task<InstanceMutationWithStorageMetadata> CommitPreparedInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageInstanceMutationCommitPreparedRequest commit,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken = default
    );
}
