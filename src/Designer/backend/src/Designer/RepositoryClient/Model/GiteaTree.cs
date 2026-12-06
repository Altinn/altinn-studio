using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Altinn.Studio.Designer.RepositoryClient.Model;

/// <summary>A page of a Git tree, as Gitea lists it.</summary>
public sealed class GiteaTree
{
    /// <summary>The entries on the page.</summary>
    [JsonPropertyName("tree")]
    public List<GiteaTreeEntry> Tree { get; set; } = [];

    /// <summary>How many entries the tree has in all.</summary>
    [JsonPropertyName("total_count")]
    public int TotalCount { get; set; }
}

/// <summary>A file or directory in a Git tree.</summary>
public sealed class GiteaTreeEntry
{
    /// <summary>The path from the repository's root.</summary>
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;

    /// <summary><c>blob</c> for a file, <c>tree</c> for a directory.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>The file's size in bytes.</summary>
    [JsonPropertyName("size")]
    public long Size { get; set; }
}
