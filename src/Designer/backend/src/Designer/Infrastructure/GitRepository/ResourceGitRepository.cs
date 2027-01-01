using System.Text.Json;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// A checkout of the repository an organization has its resources in.
/// </summary>
public class ResourceGitRepository(
    string org,
    string repository,
    string developer,
    string repositoriesRootDirectory,
    string repositoryDirectory
) : AltinnGitRepository(org, repository, developer, repositoriesRootDirectory, repositoryDirectory), IResourceFiles
{
    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <inheritdoc/>
    public Task SaveResource(string relativeFilePath, ServiceResource resource) =>
        WriteTextByRelativePath(relativeFilePath, JsonSerializer.Serialize(resource, s_jsonOptions), true);
}
