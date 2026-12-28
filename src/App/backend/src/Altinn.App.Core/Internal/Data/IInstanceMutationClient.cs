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
    /// Commits nothing, and returns the replay of the mutation committed under the idempotency key of
    /// <paramref name="preconditions"/>, or null when there is none and the instance is at the expected versions.
    /// </summary>
    Task<InstanceMutationWithStorageMetadata?> LookUpCommittedInstanceMutation(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        StorageAuthenticationMethod authenticationMethod,
        StorageWritePreconditions preconditions,
        CancellationToken cancellationToken = default
    );
}
