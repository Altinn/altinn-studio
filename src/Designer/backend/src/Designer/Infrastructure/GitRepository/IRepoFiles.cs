using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads and writes the files of a checkout of any kind of repository. Services get one from their caller, which gets it
/// from <see cref="IRepoCheckout.Edit{TFiles}"/>, so that nothing writes without the checkout's lock.
/// </summary>
public interface IRepoFiles : IRepoFilesReader
{
    /// <summary>
    /// Creates a new file or overwrites an existing and writes the text to the specified file path.
    /// </summary>
    /// <param name="relativeFilePath">File to be created/updated.</param>
    /// <param name="text">Text content to be written to the file.</param>
    /// <param name="createDirectory">False (default) if you don't want missing directory to be created. True will check if the directory exist and create it if it don't exist.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation in cancelled</param>
    Task WriteTextByRelativePath(
        string relativeFilePath,
        string text,
        bool createDirectory = false,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Creates a new file or overwrites an existing and writes the text to the specified file path.
    /// </summary>
    /// <param name="relativeFilePath">File to be created/updated.</param>
    /// <param name="stream">Content to be written to the file.</param>
    /// <param name="createDirectory">False (default) if you don't want missing directory to be created. True will check if the directory exist and create it if it don't exist.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation in cancelled</param>
    Task WriteStreamByRelativePath(
        string relativeFilePath,
        Stream stream,
        bool createDirectory = false,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes the specified file
    /// </summary>
    /// <param name="relativeFilePath">Relative path to file to be deleted.</param>
    void DeleteFileByRelativePath(string relativeFilePath);

    /// <summary>
    /// Deletes the specified file
    /// </summary>
    /// <param name="absoluteFilePath">Absolute path to file to be deleted.</param>
    void DeleteFileByAbsolutePath(string absoluteFilePath);

    /// <summary>
    /// Saves the AltinnStudioSettings to disk.
    /// </summary>
    /// <param name="altinnStudioSettings">The <see cref="AltinnStudioSettings"/> object to save. This will overwrite the existing file.</param>
    Task SaveAltinnStudioSettings(AltinnStudioSettings altinnStudioSettings);
}
