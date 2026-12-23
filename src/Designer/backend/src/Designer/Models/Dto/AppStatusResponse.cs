using System.Text.Json.Serialization;
using Altinn.Platform.Storage.Interface.Enums;

namespace Altinn.Studio.Designer.Models.Dto;

public record AppStatusResponse
{
    /// <summary>
    /// The status committed on the remote branch that a build builds, or null when there is none Designer can use.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter<AppStatus>))]
    public AppStatus? Status { get; init; }
}
