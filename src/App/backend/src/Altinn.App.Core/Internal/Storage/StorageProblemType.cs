using System.Text.Json;

namespace Altinn.App.Core.Internal.Storage;

/// <summary>
/// Reads the machine-readable <c>type</c> of a Storage problem response.
/// </summary>
internal static class StorageProblemType
{
    /// <summary>
    /// The response's body, and its problem <c>type</c>, or null when the response is not a problem with a type.
    /// </summary>
    internal static async Task<(string? Type, string Content)> Read(
        HttpResponseMessage response,
        CancellationToken cancellationToken
    )
    {
        string content = await response.Content.ReadAsStringAsync(cancellationToken);
        if (
            !string.Equals(
                response.Content.Headers.ContentType?.MediaType,
                "application/problem+json",
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return (null, content);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(content);
            return
                document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("type", out JsonElement type)
                && type.ValueKind == JsonValueKind.String
                ? (type.GetString(), content)
                : (null, content);
        }
        catch (JsonException)
        {
            return (null, content);
        }
    }
}
