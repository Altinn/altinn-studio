using System.Collections.Generic;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads the files of a checkout with data models: an app, or the repository an organization shares its models in.
/// </summary>
public interface IDataModelFilesReader : IRepoFilesReader
{
    /// <summary>
    /// Finds all schema files in App/models directory.
    /// </summary>
    IList<AltinnCoreFile> GetSchemaFiles(bool xsd = false);

    /// <summary>
    /// Gets the folder where the data models are stored.
    /// </summary>
    /// <returns>A string with the relative path to the model folder within the app.</returns>
    string GetRelativeModelFolder();

    /// <summary>
    /// Parses the filename and extracts the logical schema name.
    /// </summary>
    /// <param name="filePath">Filepath to the model - either Json Schema or Xsd.</param>
    /// <returns>The logical schema name</returns>
    string GetSchemaName(string filePath);
}
