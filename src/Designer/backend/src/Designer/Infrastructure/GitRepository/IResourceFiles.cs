using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads and writes the files of a checkout of the repository an organization has its resources in.
/// </summary>
public interface IResourceFiles : IRepoFiles
{
    /// <summary>
    /// Saves a resource.
    /// </summary>
    /// <param name="relativeFilePath">The file of the resource.</param>
    /// <param name="resource">The resource.</param>
    Task SaveResource(string relativeFilePath, ServiceResource resource);
}
