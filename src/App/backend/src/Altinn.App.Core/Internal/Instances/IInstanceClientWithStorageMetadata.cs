using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.Storage;
using Altinn.Platform.Storage.Interface.Models;

namespace Altinn.App.Core.Internal.Instances;

/// <summary>
/// The instance client's reads and writes with Storage's versions. The unit of work reads through it, so
/// <see cref="Validation.ValidatorStorageReadCheck"/> does not check its reads.
/// </summary>
internal interface IInstanceClientWithStorageMetadata
{
    Task<InstanceWithStorageMetadata> GetInstanceWithStorageMetadata(
        string app,
        string org,
        int instanceOwnerPartyId,
        Guid instanceId,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    Task<InstanceWithStorageMetadata> GetInstanceWithStorageMetadata(
        Instance instance,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    Task<InstanceWithStorageMetadata> CreateInstanceWithStorageMetadata(
        string org,
        string app,
        Instance instanceTemplate,
        StorageAuthenticationMethod? authenticationMethod = null,
        CancellationToken cancellationToken = default
    );

    Task<InstanceWithStorageMetadata> UpdatePresentationTextsWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        PresentationTexts presentationTexts,
        StorageAuthenticationMethod? authenticationMethod = null,
        StorageWritePreconditions? preconditions = null,
        CancellationToken cancellationToken = default
    );

    Task<InstanceWithStorageMetadata> UpdateDataValuesWithStorageMetadata(
        int instanceOwnerPartyId,
        Guid instanceGuid,
        DataValues dataValues,
        StorageAuthenticationMethod? authenticationMethod = null,
        StorageWritePreconditions? preconditions = null,
        CancellationToken cancellationToken = default
    );

    Task<InstanceWithStorageMetadata> UpdateProcessAndEventsWithStorageMetadata(
        Instance instance,
        List<InstanceEvent> events,
        StorageAuthenticationMethod? authenticationMethod = null,
        StorageWritePreconditions? preconditions = null,
        CancellationToken cancellationToken = default
    );
}
