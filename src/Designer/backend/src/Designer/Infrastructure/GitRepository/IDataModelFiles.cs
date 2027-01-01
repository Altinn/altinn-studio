using System.IO;
using System.Threading.Tasks;
using System.Xml.Schema;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads and writes the files of a checkout with data models.
/// </summary>
public interface IDataModelFiles : IDataModelFilesReader, IRepoFiles
{
    /// <summary>
    /// Saves the Json Schema file representing the application model to disk.
    /// </summary>
    /// <param name="jsonSchema">The Json Schema that should be persisted</param>
    /// <param name="modelName">The name of the model without extensions. This will be used as filename.</param>
    /// <returns>A string containing the relative path to the file saved.</returns>
    Task<string> SaveJsonSchema(string jsonSchema, string modelName);

    /// <summary>
    /// Saves the Xsd to the disk.
    /// </summary>
    /// <param name="xmlSchema">Xml schema to be saved.</param>
    /// <param name="fileName">The filename of the file to be saved excluding path.</param>
    /// <returns>A string containing the relative path to the file saved.</returns>
    Task<string> SaveXsd(XmlSchema xmlSchema, string fileName);

    /// <summary>
    /// Deletes model metadata file as it is generated on the fly and does not need to be in the repo.
    /// </summary>
    /// <param name="modelMetadataFilePath">The full relative path to the model metadata</param>
    void DeleteModelMetadata(string modelMetadataFilePath);
}
