using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads the files of a checkout of any kind of repository. A reader takes no lock, so it may see a change that another
/// request is halfway through.
/// </summary>
public interface IRepoFilesReader
{
    /// <summary>
    /// Whose checkout of which repository this is.
    /// </summary>
    AltinnRepoEditingContext EditingContext { get; }

    /// <summary>
    /// What the repository holds, which its name decides.
    /// </summary>
    RepositoryKind Kind { get; }

    /// <summary>
    /// Full path to where this particular repository resides on-disk.
    /// </summary>
    string RepositoryDirectory { get; }

    /// <summary>
    /// Find all files based on the specified search pattern(s). If multiple patterns are provided
    /// a search will be done for each pattern and the result sets will be merged. The search is
    /// case insensitive.
    /// </summary>
    /// <param name="searchPatterns">The pattern to search for ie. *.json.schema.</param>
    /// <param name="recursive">True if it should search recursively through all sub-folders, false if it should only search the provided folder.</param>
    IEnumerable<string> FindFiles(string[] searchPatterns, bool recursive = true);

    /// <summary>
    /// Checks if a file exists within the repository.
    /// </summary>
    /// <param name="relativeFilePath">Relative path to file to check for existence.</param>
    bool FileExistsByRelativePath(string relativeFilePath);

    /// <summary>
    /// Checks if a directory exists within the repository.
    /// </summary>
    /// <param name="relativeDirectoryPath">Relative path to directory to check for existence.</param>
    bool DirectoryExistsByRelativePath(string relativeDirectoryPath);

    /// <summary>
    /// Returns the content of a file path relative to the repository directory
    /// </summary>
    /// <param name="relativeFilePath">The relative path to the file.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation in cancelled</param>
    /// <returns>A string containing the file content</returns>
    Task<string> ReadTextByRelativePath(string relativeFilePath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns fileStream of a file path relative to the repository directory.
    /// </summary>
    /// <param name="relativeFilePath">The relative path to the file.</param>
    /// <returns>A <see cref="Stream"/>.</returns>
    Stream OpenStreamByRelativePath(string relativeFilePath);

    /// <summary>
    /// Gets a <see cref="AltinnCoreFile"/> representation of a file. This does not load any
    /// file contents but i do ensure the file exists ang gives some easy handles to file location and url
    /// </summary>
    /// <param name="relativeFilepath">The relative path to the file seen from the repository root.</param>
    AltinnCoreFile GetAltinnCoreFileByRelativePath(string relativeFilepath);

    /// <summary>
    /// Gets the settings for this repository, with defaults for what <c>.altinnstudio/settings.json</c> does not say.
    /// </summary>
    Task<AltinnStudioSettings> GetAltinnStudioSettings();
}
