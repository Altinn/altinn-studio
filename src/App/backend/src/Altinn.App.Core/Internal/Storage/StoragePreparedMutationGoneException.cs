using System.Net;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// Storage has no prepared mutation to commit: it was never prepared, it was discarded, or it expired.
/// </summary>
internal sealed class StoragePreparedMutationGoneException : PlatformHttpException
{
    internal const string NotFoundErrorCode = "prepared_mutation_not_found";
    internal const string ExpiredErrorCode = "prepared_mutation_expired";

    private StoragePreparedMutationGoneException(PlatformHttpResponse response, string message)
        : base(response, message) { }

    internal static async Task<StoragePreparedMutationGoneException?> TryCreate(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Gone))
        {
            return null;
        }

        (string? type, string content) = await StorageProblemType.Read(response, cancellationToken);
        if (type is not (NotFoundErrorCode or ExpiredErrorCode))
        {
            return null;
        }

        string message = $"{(int)response.StatusCode} - {response.ReasonPhrase} - {content}";
        PlatformHttpResponse snapshot = await PlatformHttpResponse.Snapshot(response, cancellationToken);
        return new StoragePreparedMutationGoneException(snapshot, message);
    }
}
