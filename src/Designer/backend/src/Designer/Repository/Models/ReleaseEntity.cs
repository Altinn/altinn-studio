#nullable disable
using System.Collections.Generic;
using Altinn.Platform.Storage.Interface.Enums;
using Newtonsoft.Json;

namespace Altinn.Studio.Designer.Repository.Models;

/// <summary>
/// Release entity for a db
/// </summary>
public class ReleaseEntity : BaseEntity
{
    /// <summary>
    /// TagName
    /// </summary>
    [JsonProperty("tagName")]
    public string TagName { get; set; }

    /// <summary>
    /// Name
    /// </summary>
    [JsonProperty("name")]
    public string Name { get; set; }

    /// <summary>
    /// Body
    /// </summary>
    [JsonProperty("body")]
    public string Body { get; set; }

    /// <summary>
    /// TargetCommitish
    /// </summary>
    [JsonProperty("targetCommitish")]
    public string TargetCommitish { get; set; }

    /// <summary>
    /// Name of the branch the release was built from. Not available for releases created before this was tracked.
    /// </summary>
    [JsonProperty("branch")]
    public string Branch { get; set; }

    /// <summary>
    /// Inputs that were used to build the app release.
    /// </summary>
    [JsonProperty("buildInputs")]
    public ReleaseBuildInputsEntity BuildInputs { get; set; }

    /// <summary>
    /// The status in applicationmetadata.json in the built commit, so the release list can show it without reading the
    /// commit. Not available for releases created before this was tracked, or built from a commit without a status.
    /// </summary>
    [JsonProperty("appStatus")]
    public AppStatus? AppStatus { get; set; }

    /// <summary>
    /// Build
    /// </summary>
    [JsonProperty("build")]
    public BuildEntity Build { get; set; }
}

/// <summary>
/// Build input snapshot for a release.
/// </summary>
public class ReleaseBuildInputsEntity
{
    /// <summary>
    /// Maskinporten scopes included in the build.
    /// </summary>
    [JsonProperty("maskinportenScopes")]
    public List<string> MaskinportenScopes { get; set; }

    /// <summary>
    /// The record of the accepted release: the labels the build writes on its image, by their names.
    /// </summary>
    [JsonProperty("releaseRecord")]
    public Dictionary<string, string> ReleaseRecord { get; set; }
}
