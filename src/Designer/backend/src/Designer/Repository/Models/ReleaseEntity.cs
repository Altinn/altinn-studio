#nullable disable
using System.Collections.Generic;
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
    /// The runtime version, or <c>null</c> for a legacy app.
    /// </summary>
    [JsonProperty("runtimeVersion")]
    public int? RuntimeVersion { get; set; }

    /// <summary>
    /// The exact version of the forms app library, for a forms app.
    /// </summary>
    [JsonProperty("formsAppLibraryVersion")]
    public string FormsAppLibraryVersion { get; set; }

    /// <summary>
    /// The app spec as JSON, for a release with a runtime version.
    /// </summary>
    [JsonProperty("appSpec")]
    public string AppSpec { get; set; }
}
