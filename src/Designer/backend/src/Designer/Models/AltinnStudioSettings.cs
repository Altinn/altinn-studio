#nullable disable
using System.Collections.Generic;
using System.Text.Json.Serialization;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.Designer.Enums;

namespace Altinn.Studio.Designer.Models;

/// <summary>
/// Class representing the settings found in .altinnstudio/settings.json
/// </summary>
public class AltinnStudioSettings
{
    /// <summary>
    /// The type of Altinn repository ie. if this an app or data-models repository.
    /// </summary>
    [JsonPropertyName("repoType")]
    public AltinnRepositoryType RepoType { get; set; }

    [JsonPropertyName("imports")]
    public ImportedResources Imports { get; set; }

    /// <summary>
    /// The version of the generator that makes C# models from the app's data models. See
    /// <see cref="DataModelGeneratorOptions"/>. New apps get the latest version. When Designer reads settings without
    /// a version, it replaces the <c>useNullableReferenceTypes</c> setting of earlier apps with the version that
    /// matches it, so regenerating their models changes nothing.
    /// </summary>
    [JsonPropertyName("dataModelGeneratorVersion")]
    public int? DataModelGeneratorVersion { get; set; }

    /// <summary>
    /// The generator options of <see cref="DataModelGeneratorVersion"/>.
    /// </summary>
    public DataModelGeneratorOptions GetDataModelGeneratorOptions() =>
        DataModelGeneratorOptions.FromVersionNumber(
            DataModelGeneratorVersion ?? DataModelGeneratorOptions.VersionWithoutVersionSetting(false)
        );

    /// <summary>
    /// The list of custom templates used to create this application.
    /// </summary>
    public List<CustomTemplateReference> Templates { get; set; } = [];
}

public class ImportedResources
{
    [JsonPropertyName("codeLists")]
    public Dictionary<string, ImportMetadata> CodeLists { get; set; }
}

public class ImportMetadata
{
    [JsonPropertyName("importDate")]
    public string ImportDate { get; set; }

    [JsonPropertyName("importSource")]
    public string ImportSource { get; set; }

    [JsonPropertyName("version")]
    public string Version { get; set; }
}
