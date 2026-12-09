#nullable disable

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Platform.Storage.Models;

namespace Altinn.Platform.Storage.Services;

/// <summary>
/// This interface describes the required methods and features of a signing service implementation.
/// </summary>
public interface ISigningService
{
    /// <summary>
    /// Create signature document for given data elements, this includes creating md5 hash for all blobs listed.
    /// </summary>
    /// <param name="instanceGuid">The instance guid</param>
    /// <param name="signRequest">Sign request containing data element ids and sign status</param>
    /// <param name="performedBy">User id or org no for the authenticated user</param>
    /// <param name="cancellationToken">CancellationToken</param>
    Task<SignDocumentCreateResult> CreateSignDocument(
        Guid instanceGuid,
        SignRequest signRequest,
        string performedBy,
        CancellationToken cancellationToken,
        int? expectedInstanceVersion = null,
        int? expectedProcessStateVersion = null
    );

    /// <summary>
    /// Stages the sign document of a prepared mutation's sign as <see cref="CreateSignDocument"/> stores it, and finds
    /// the signee's earlier sign documents for the mutation to replace. The mutation checks the sign document's data
    /// type as it checks its creates, and the caller cleans up the staged blob if the mutation is not stored.
    /// </summary>
    /// <param name="instanceGuid">The instance guid</param>
    /// <param name="instance">The instance as read before the mutation</param>
    /// <param name="application">The instance's application</param>
    /// <param name="signRequest">Sign request containing the signee, data element ids and sign status</param>
    /// <param name="signedBlobStoragePaths">The blob of each listed data element as the mutation leaves it</param>
    /// <param name="signedTime">The mutation's time, which the sign document is signed and created at</param>
    /// <param name="createdBy">User id or org no for the authenticated user</param>
    /// <param name="cancellationToken">CancellationToken</param>
    /// <returns>The staged sign document, or the error to answer with when the sign cannot be made.</returns>
    Task<(PreparedSignDocument SignDocument, ServiceError ServiceError)> PrepareSignDocument(
        Guid instanceGuid,
        Instance instance,
        Application application,
        SignRequest signRequest,
        IReadOnlyDictionary<Guid, string> signedBlobStoragePaths,
        DateTime signedTime,
        string createdBy,
        CancellationToken cancellationToken
    );
}
