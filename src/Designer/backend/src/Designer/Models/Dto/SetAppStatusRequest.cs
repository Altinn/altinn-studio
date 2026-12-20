using System.Text.Json.Serialization;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Studio.Designer.Models.Dto;

public record SetAppStatusRequest
{
    [JsonConverter(typeof(JsonStringEnumConverter<AppStatus>))]
    public required AppStatus Status { get; init; }

    /// <summary>
    /// What to do with other uncommitted changes to applicationmetadata.json. Without it, such changes refuse the
    /// request.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<OtherAppMetadataChanges>))]
    public OtherAppMetadataChanges? OtherChanges { get; init; }
}

public enum OtherAppMetadataChanges
{
    /// <summary>Commit them with the status.</summary>
    Include,

    /// <summary>Discard them and commit only the status.</summary>
    Discard,
}
