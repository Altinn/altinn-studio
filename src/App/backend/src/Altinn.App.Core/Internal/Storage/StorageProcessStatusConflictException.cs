using System.Net;
using Altinn.App.Core.Helpers;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// Identifies Storage's machine-readable process-status compare-and-set conflict.
/// </summary>
internal sealed class StorageProcessStatusConflictException : PlatformHttpException
{
    internal const string ErrorCode = "process_status_conflict";

    private StorageProcessStatusConflictException(PlatformHttpResponse response, string message)
        : base(response, message) { }

    internal static async Task<StorageProcessStatusConflictException?> TryCreate(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        if (response.StatusCode != HttpStatusCode.Conflict)
        {
            return null;
        }

        (string? type, string content) = await StorageProblemType.Read(response, cancellationToken);
        if (!string.Equals(type, ErrorCode, StringComparison.Ordinal))
        {
            return null;
        }

        string message = $"{(int)response.StatusCode} - {response.ReasonPhrase} - {content}";
        PlatformHttpResponse snapshot = await PlatformHttpResponse.Snapshot(response, cancellationToken);
        return new StorageProcessStatusConflictException(snapshot, message);
    }
}
