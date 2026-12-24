#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Schema;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// A checkout of a repository with data models: the one an organization shares its models in, or an app.
/// </summary>
public class DataModelGitRepository(
    string org,
    string repository,
    string developer,
    string repositoriesRootDirectory,
    string repositoryDirectory
) : AltinnGitRepository(org, repository, developer, repositoriesRootDirectory, repositoryDirectory), IDataModelFiles
{
    /// <summary>
    /// The folder of the data models. A shared repository has them in the same place as an app.
    /// </summary>
    protected const string ModelFolderPath = "App/models/";

    private const string SchemaFilePatternJson = "*.schema.json";
    private const string SchemaFilePatternXsd = "*.xsd";

    /// <inheritdoc/>
    public IList<AltinnCoreFile> GetSchemaFiles(bool xsd = false)
    {
        string schemaFilesPattern = xsd ? SchemaFilePatternXsd : SchemaFilePatternJson;
        string schemaFilesPath = Path.Combine(ModelFolderPath, schemaFilesPattern);
        IEnumerable<string> schemaFiles;

        try
        {
            schemaFiles = FindFiles(new[] { schemaFilesPath });
        }
        catch (DirectoryNotFoundException)
        {
            schemaFiles = new List<string>();
        }

        var altinnCoreSchemaFiles = MapFilesToAltinnCoreFiles(schemaFiles);

        return altinnCoreSchemaFiles;
    }

    private List<AltinnCoreFile> MapFilesToAltinnCoreFiles(IEnumerable<string> schemaFiles)
    {
        List<AltinnCoreFile> altinnCoreSchemaFiles = new();

        foreach (string file in schemaFiles)
        {
            altinnCoreSchemaFiles.Add(AltinnCoreFile.CreateFromPath(file, RepositoryDirectory));
        }

        return altinnCoreSchemaFiles;
    }

    /// <inheritdoc/>
    public string GetRelativeModelFolder()
    {
        return ModelFolderPath;
    }

    /// <inheritdoc/>
    public string GetSchemaName(string filePath)
    {
        var fileInfo = new FileInfo(filePath);

        if (fileInfo.Extension.ToLower() == ".json" && fileInfo.Name.EndsWith(".schema.json"))
        {
            return fileInfo.Name.Remove(fileInfo.Name.ToLower().IndexOf(".schema.json"));
        }
        if (fileInfo.Extension.ToLower() == ".xsd")
        {
            return fileInfo.Name.Remove(fileInfo.Name.ToLower().IndexOf(".xsd"));
        }

        return string.Empty;
    }

    /// <inheritdoc/>
    public async Task<string> SaveJsonSchema(string jsonSchema, string modelName)
    {
        string relativeFilePath = GetPathToModelJsonSchema(modelName);
        await WriteTextByRelativePath(relativeFilePath, jsonSchema, true);

        return relativeFilePath;
    }

    /// <inheritdoc/>
    public async Task<string> SaveXsd(MemoryStream xsdMemoryStream, string fileName)
    {
        string filePath = Path.Combine(GetRelativeModelFolder(), fileName);
        xsdMemoryStream.Position = 0;
        await WriteStreamByRelativePath(filePath, xsdMemoryStream, true);
        xsdMemoryStream.Position = 0;

        return filePath;
    }

    /// <summary>
    /// Saves the Xsd to the disk.
    /// </summary>
    /// <param name="xsd">String representing the Xsd to be saved.</param>
    /// <param name="fileName">The filename of the file to be saved excluding path.</param>
    /// <returns>A string containing the relative path to the file saved.</returns>
    public async Task<string> SaveXsd(string xsd, string fileName)
    {
        string filePath = Path.Combine(ModelFolderPath, fileName);
        await WriteTextByRelativePath(filePath, xsd, true);

        return filePath;
    }

    /// <inheritdoc/>
    public async Task<string> SaveXsd(XmlSchema xmlSchema, string fileName)
    {
        string xsd = await SerializeXsdToString(xmlSchema);
        return await SaveXsd(xsd, fileName);
    }

    /// <summary>
    /// Serializes the XSD to the text of its file.
    /// </summary>
    public static async Task<string> SerializeXsdToString(XmlSchema xmlSchema)
    {
        string xsd;
        await using (var sw = new Utf8StringWriter())
        await using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { Indent = true, Async = true }))
        {
            xmlSchema.Write(xw);
            xsd = sw.ToString();
        }

        return xsd;
    }

    /// <inheritdoc/>
    public void DeleteModelMetadata(string modelMetadataFilePath)
    {
        if (FileExistsByRelativePath(modelMetadataFilePath))
        {
            string absolutePath = GetAbsoluteFileOrDirectoryPathSanitized(modelMetadataFilePath);
            File.Delete(absolutePath);
        }
    }

    /// <summary>
    /// Gets the relative path to a json schema model.
    /// </summary>
    /// <param name="modelName">The name of the model without extensions.</param>
    /// <returns>A string with the relative path to the model file, including file extension. </returns>
    private string GetPathToModelJsonSchema(string modelName)
    {
        return Path.Combine(ModelFolderPath, $"{modelName}.schema.json");
    }

    /// <summary>
    /// String writer that ensures UTF8 is used.
    /// </summary>
    private sealed class Utf8StringWriter : StringWriter
    {
        /// <inheritdoc/>
        public override Encoding Encoding => Encoding.UTF8;
    }
}
