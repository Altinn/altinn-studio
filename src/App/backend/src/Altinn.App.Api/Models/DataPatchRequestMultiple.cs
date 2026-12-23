using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Altinn.App.Api.Controllers;

namespace Altinn.App.Api.Models;

/// <summary>
/// Represents the request to patch data on the <see cref="DataController"/> in the
/// version that supports multiple data models in the same request.
/// </summary>
internal class DataPatchRequestMultiple
{
    /// <summary>
    /// The process-state version the caller expects the instance to have.
    /// When supplied and the current version differs, the request fails with 412 before any data is touched.
    /// When omitted, no process-state admission check is performed.
    /// </summary>
    [JsonPropertyName("expectedProcessStateVersion")]
    public int? ExpectedProcessStateVersion { get; init; }

    /// <summary>
    /// The Patch operations to perform.
    /// </summary>
    [JsonPropertyName("patches"), Required]
    public required List<PatchListItem> Patches { get; init; }

    /// <summary>
    /// Item class for the list of patches with Id
    /// </summary>
    /// <param name="DataElementId">The guid for the data element this patch applies to</param>
    /// <param name="Patch">The JSON Patch (RFC 6902) to apply to the data element, as an ordered list of operations</param>
    public record PatchListItem(
        [property: JsonPropertyName("dataElementId")] Guid DataElementId,
        [property: JsonPropertyName("patch")] List<JsonPatchOperation> Patch
    );

    /// <summary>
    /// List of validators to ignore during the patch operation.
    /// Issues from these validators will not be run during the save operation, but the validator will run on process/next
    /// </summary>
    [JsonPropertyName("ignoredValidators")]
    public List<string>? IgnoredValidators { get; init; }
}
