#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Altinn.Platform.Storage.Interface.Models;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.DataModeling.Converter.Csharp;
using Altinn.Studio.DataModeling.Converter.Interfaces;
using Altinn.Studio.DataModeling.Converter.Json;
using Altinn.Studio.DataModeling.Converter.Json.Strategy;
using Altinn.Studio.DataModeling.Converter.Metadata;
using Altinn.Studio.DataModeling.Converter.Xml;
using Altinn.Studio.DataModeling.Json.Keywords;
using Altinn.Studio.DataModeling.Metamodel;
using Altinn.Studio.DataModeling.Templates;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Exceptions.DataModeling;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Json.Schema;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Implementation of the <see cref="ISchemaModelService"/> providing methods
/// to work on the schema models (JSON Schema, XSD and generated C# classes)
/// within a repository. A repository can be either of app or data models type in which
/// the schema files will be found in different locations.
/// </summary>
public class SchemaModelService : ISchemaModelService
{
    private static readonly XNamespace s_xmlSchemaNamespace = "http://www.w3.org/2001/XMLSchema";

    private readonly IAltinnGitRepositoryFactory _altinnGitRepositoryFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ServiceRepositorySettings _serviceRepositorySettings;
    private readonly IXmlSchemaToJsonSchemaConverter _xmlSchemaToJsonSchemaConverter;
    private readonly IJsonSchemaToXmlSchemaConverter _jsonSchemaToXmlSchemaConverter;
    private readonly IModelMetadataToCsharpConverter _modelMetadataToCsharpConverter;
    private readonly IApplicationMetadataService _applicationMetadataService;
    private readonly IAppVersionService _appVersionService;

    /// <summary>
    /// Initializes a new instance of the <see cref="SchemaModelService"/> class.
    /// </summary>
    /// <param name="altinnGitRepositoryFactory">
    /// Factory class that knows how to create types of <see cref="AltinnGitRepository"/>
    /// </param>
    /// <param name="loggerFactory">
    /// Factory class that knows how to create an instance of <see cref="ILogger"/>.
    /// </param>
    /// <param name="serviceRepositorySettings">
    /// Settings for the ServiceRepository. Service is the old name on Apps. This settings class contains
    /// a lot, only use the parts related to SchemaModels to make it easier to separate out later.
    /// </param>
    /// <param name="xmlSchemaToJsonSchemaConverter">
    /// Class for converting Xml schemas to Json schemas.</param>
    /// <param name="jsonSchemaToXmlSchemaConverter">
    /// Class for converting Json schemas to Xml schemas.</param>
    /// <param name="modelMetadataToCsharpConverter">C# model generator</param>
    /// <param name="applicationMetadataService"></param>
    /// <param name="appVersionService"></param>
    public SchemaModelService(
        IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
        ILoggerFactory loggerFactory,
        ServiceRepositorySettings serviceRepositorySettings,
        IXmlSchemaToJsonSchemaConverter xmlSchemaToJsonSchemaConverter,
        IJsonSchemaToXmlSchemaConverter jsonSchemaToXmlSchemaConverter,
        IModelMetadataToCsharpConverter modelMetadataToCsharpConverter,
        IApplicationMetadataService applicationMetadataService,
        IAppVersionService appVersionService
    )
    {
        _altinnGitRepositoryFactory = altinnGitRepositoryFactory;
        _loggerFactory = loggerFactory;
        _serviceRepositorySettings = serviceRepositorySettings;
        _xmlSchemaToJsonSchemaConverter = xmlSchemaToJsonSchemaConverter;
        _jsonSchemaToXmlSchemaConverter = jsonSchemaToXmlSchemaConverter;
        _modelMetadataToCsharpConverter = modelMetadataToCsharpConverter;
        _applicationMetadataService = applicationMetadataService;
        _appVersionService = appVersionService;
    }

    /// <inheritdoc/>
    public IList<AltinnCoreFile> GetSchemaFiles(AltinnRepoEditingContext altinnRepoEditingContext, bool xsd = false)
    {
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        return altinnAppGitRepository.GetSchemaFiles(xsd);
    }

    /// <inheritdoc/>
    public async Task<string> GetSchema(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string relativeFilePath,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        return await altinnAppGitRepository.ReadTextByRelativePath(relativeFilePath, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateSchema(
        IDataModelFiles files,
        string relativeFilePath,
        string jsonContent,
        bool saveOnly = false,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var schemaFileName = files.GetSchemaName(relativeFilePath);
        var jsonSchema = JsonSchemaKeywords.FromText(jsonContent);
        var serializedJsonContent = SerializeJson(jsonSchema);

        await files.SaveJsonSchema(serializedJsonContent, schemaFileName);

        files.DeleteModelMetadata(relativeFilePath.Replace(".schema.json", ".metadata.json"));

        if (saveOnly)
        {
            // Only save updated JSON schema - no model file generation
            await files.WriteTextByRelativePath(relativeFilePath, serializedJsonContent, true, cancellationToken);
            return;
        }

        if (files is not IAppFiles app)
        {
            // Data models repository - save JSON and update XSD
            await files.WriteTextByRelativePath(relativeFilePath, serializedJsonContent, true, cancellationToken);
            await UpdateXsdFromJsonSchema(files, jsonSchema, schemaFileName);
            return;
        }

        ApplicationMetadata applicationMetadata = await app.GetApplicationMetadata();
        AltinnStudioSettings altinnStudioSettings = await app.GetAltinnStudioSettings();
        bool isV9OrNewer = _appVersionService.IsV9App(app.EditingContext);
        ModelMetadata modelMetadata = GetModelMetadataForCsharpGeneration(serializedJsonContent, jsonSchema);
        (string csharpClasses, XmlSchema xsd) = GenerateAppModelFiles(
            schemaFileName,
            jsonSchema,
            modelMetadata,
            applicationMetadata,
            altinnStudioSettings.UseNullableReferenceTypes,
            isV9OrNewer
        );

        await app.SaveCSharpClasses(csharpClasses, schemaFileName);
        await app.SaveApplicationMetadata(applicationMetadata);
        await app.SaveXsd(xsd, Path.ChangeExtension(schemaFileName, "xsd"));
    }

    /// <inheritdoc/>
    public async Task<GeneratedDatamodel> GenerateDatamodel(GenerateDatamodelRequest request)
    {
        var jsonSchema = JsonSchemaKeywords.FromText(request.Schema.ToJsonString());
        string serializedJsonContent = SerializeJson(jsonSchema);
        ModelMetadata modelMetadata = GetModelMetadataForCsharpGeneration(serializedJsonContent, jsonSchema);
        ApplicationMetadata applicationMetadata = request.ApplicationMetadata;
        applicationMetadata.DataTypes ??= [];
        ThrowIfNewDatamodelConflicts(applicationMetadata, request.ModelName, modelMetadata.GetRootElement().TypeName);
        (string csharpClasses, XmlSchema xsd) = GenerateAppModelFiles(
            request.ModelName,
            jsonSchema,
            modelMetadata,
            applicationMetadata,
            request.UseNullableReferenceTypes,
            request.IsV9OrNewer
        );

        return new GeneratedDatamodel(
            serializedJsonContent,
            csharpClasses,
            await DataModelGitRepository.SerializeXsdToString(xsd),
            AltinnAppGitRepository.SerializeApplicationMetadata(applicationMetadata)
        );
    }

    /// <summary>
    /// Refuses a new data model whose name or C# class another data type already has.
    /// </summary>
    private static void ThrowIfNewDatamodelConflicts(
        ApplicationMetadata applicationMetadata,
        string modelName,
        string typeName
    )
    {
        bool isExistingDatamodel = applicationMetadata.DataTypes.Exists(dataType =>
            dataType.Id == modelName && dataType.AppLogic?.ClassRef is not null
        );
        if (isExistingDatamodel)
        {
            return;
        }

        DataType dataTypeWithTheName = applicationMetadata.DataTypes.Find(dataType =>
            string.Equals(dataType.Id, modelName, StringComparison.OrdinalIgnoreCase)
        );
        if (dataTypeWithTheName is not null)
        {
            throw new DataTypeWithTheSameNameExists(dataTypeWithTheName.Id);
        }

        DataModelClassRef.ThrowIfAnotherDataTypeHasClass(applicationMetadata, typeName);
    }

    /// <summary>
    /// Generates the C# classes and the XSD of an app data model, and adds or updates its data type in
    /// <paramref name="applicationMetadata"/>.
    /// </summary>
    private (string CsharpClasses, XmlSchema Xsd) GenerateAppModelFiles(
        string schemaFileName,
        JsonSchema jsonSchema,
        ModelMetadata modelMetadata,
        ApplicationMetadata applicationMetadata,
        bool useNullableReferenceTypes,
        bool isV9OrNewer
    )
    {
        string csharpModelName = modelMetadata.GetRootElement().TypeName;
        string csharpClasses = CreateCSharpClasses(modelMetadata, applicationMetadata, useNullableReferenceTypes);
        XmlSchema xsd = _jsonSchemaToXmlSchemaConverter.Convert(jsonSchema);
        UpdateApplicationWithAppLogicModel(applicationMetadata, schemaFileName, csharpModelName, isV9OrNewer);

        return (csharpClasses, xsd);
    }

    private async Task UpdateXsdFromJsonSchema(IDataModelFiles files, JsonSchema jsonSchema, string schemaFileName)
    {
        XmlSchema xsd = _jsonSchemaToXmlSchemaConverter.Convert(jsonSchema);
        await files.SaveXsd(xsd, Path.ChangeExtension(schemaFileName, "xsd"));
    }

    private ModelMetadata GetModelMetadataForCsharpGeneration(string jsonContent, JsonSchema jsonSchema)
    {
        var jsonSchemaConverterStrategy = JsonSchemaConverterStrategyFactory.SelectStrategy(jsonSchema);
        var metamodelConverter = new JsonSchemaToMetamodelConverter(jsonSchemaConverterStrategy.GetAnalyzer());
        return metamodelConverter.Convert(jsonContent);
    }

    public async Task<ModelMetadata> GenerateModelMetadataFromJsonSchema(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string relativeFilePath,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );
        var jsonContent = await altinnAppGitRepository.ReadTextByRelativePath(relativeFilePath, cancellationToken);
        var jsonSchema = JsonSchemaKeywords.FromText(jsonContent);
        return GetModelMetadataForCsharpGeneration(jsonContent, jsonSchema);
    }

    /// <inheritdoc/>
    public async Task<bool> AreModelFilesOutOfDate(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string relativeFilePath,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var altinnAppGitRepository = _altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            altinnRepoEditingContext.Org,
            altinnRepoEditingContext.Repo,
            altinnRepoEditingContext.Developer
        );

        // A data models repository has no generated C# classes to compare against.
        if (altinnAppGitRepository.Kind == RepositoryKind.DataModels)
        {
            return false;
        }

        string schemaFileName = altinnAppGitRepository.GetSchemaName(relativeFilePath);
        string modelFolder = altinnAppGitRepository.GetRelativeModelFolder();
        string csharpModelPath = Path.Combine(modelFolder, $"{schemaFileName}.cs");
        string xsdModelPath = Path.Combine(modelFolder, $"{schemaFileName}.xsd");
        if (
            !altinnAppGitRepository.FileExistsByRelativePath(csharpModelPath)
            || !altinnAppGitRepository.FileExistsByRelativePath(xsdModelPath)
        )
        {
            return true;
        }

        string jsonContent = await altinnAppGitRepository.ReadTextByRelativePath(relativeFilePath, cancellationToken);
        var jsonSchema = JsonSchemaKeywords.FromText(jsonContent);
        string expectedCsharpClasses;
        try
        {
            ModelMetadata modelMetadata = GetModelMetadataForCsharpGeneration(jsonContent, jsonSchema);
            expectedCsharpClasses = await GenerateCSharpClasses(altinnAppGitRepository, modelMetadata);
        }
        catch (Exception e)
            when (e
                    is MetamodelConvertException
                        or JsonSchemaConvertException
                        or CsharpGenerationException
                        or CsharpCompilationException
            )
        {
            return true;
        }
        string storedCsharpClasses = await altinnAppGitRepository.ReadTextByRelativePath(
            csharpModelPath,
            cancellationToken
        );

        return !NormalizeLineEndings(expectedCsharpClasses)
            .Equals(NormalizeLineEndings(storedCsharpClasses), StringComparison.Ordinal);
    }

    private static string NormalizeLineEndings(string text)
    {
        return text.ReplaceLineEndings("\n");
    }

    /// <summary>
    /// Builds a JSON schema based on the uploaded XSD.
    /// </summary>
    /// <remarks>
    /// This operation is using the new data modeling library.
    /// </remarks>
    /// <param name="files">The files to change.</param>
    /// <param name="fileNameWithExtension">The name of the file being uploaded.</param>
    /// <param name="xsdStream">Stream representing the XSD.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    public async Task<string> BuildSchemaFromXsd(
        IDataModelFiles files,
        string fileNameWithExtension,
        Stream xsdStream,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        MemoryStream xsdMemoryStream = GetXsdMemoryStream(xsdStream);
        JsonSchema jsonSchema = GenerateJsonSchemaFromXsd(xsdMemoryStream);
        string serializedJsonContent = SerializeJson(jsonSchema);

        if (files is not IAppFiles app)
        {
            await files.WriteTextByRelativePath(
                Path.ChangeExtension(fileNameWithExtension, "schema.json"),
                serializedJsonContent,
                true,
                cancellationToken
            );
            return serializedJsonContent;
        }

        /* From here repository is assumed to be for an app. Validate with a Directory.Exist check? */
        await SaveModelFilesFromXsd(app, fileNameWithExtension, xsdMemoryStream, jsonSchema, serializedJsonContent);

        return serializedJsonContent;
    }

    /// <inheritdoc/>
    public async Task<string> ReplaceSchemaFromXsd(
        IDataModelFiles files,
        string relativeFilePath,
        Stream xsdStream,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!files.FileExistsByRelativePath(relativeFilePath))
        {
            throw new FileNotFoundException(
                $"The data model {relativeFilePath} does not exist and cannot be replaced.",
                relativeFilePath
            );
        }

        string schemaFileName = files.GetSchemaName(relativeFilePath);
        MemoryStream xsdMemoryStream = RenameXsdRootElement(GetXsdMemoryStream(xsdStream), schemaFileName);
        JsonSchema jsonSchema = GenerateJsonSchemaFromXsd(xsdMemoryStream);
        string serializedJsonContent = SerializeJson(jsonSchema);

        if (files is not IAppFiles app)
        {
            await files.WriteTextByRelativePath(relativeFilePath, serializedJsonContent, true, cancellationToken);
            await UpdateXsdFromJsonSchema(files, jsonSchema, schemaFileName);
            return serializedJsonContent;
        }

        await SaveModelFilesFromXsd(app, $"{schemaFileName}.xsd", xsdMemoryStream, jsonSchema, serializedJsonContent);
        files.DeleteModelMetadata(Path.Combine(files.GetRelativeModelFolder(), $"{schemaFileName}.metadata.json"));

        return serializedJsonContent;
    }

    /// <summary>
    /// Renames the root element of the XSD to the name of the model, so that a replaced model keeps
    /// the element name it is known by in the app. The root element is the first global element in
    /// the schema, which is the one the XSD to JSON schema conversion treats as the root as well.
    /// </summary>
    private static MemoryStream RenameXsdRootElement(MemoryStream xsdMemoryStream, string rootElementName)
    {
        if (string.IsNullOrEmpty(rootElementName))
        {
            return xsdMemoryStream;
        }

        XDocument xsdDocument;
        try
        {
            xsdDocument = XDocument.Load(xsdMemoryStream, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            // Leave invalid XML to the conversion, which reports it to the user
            xsdMemoryStream.Position = 0;
            return xsdMemoryStream;
        }

        XElement rootElement = xsdDocument
            .Root?.Elements(s_xmlSchemaNamespace + "element")
            .FirstOrDefault(element => element.Attribute("name") is not null);
        if (rootElement is null)
        {
            xsdMemoryStream.Position = 0;
            return xsdMemoryStream;
        }

        rootElement.SetAttributeValue("name", rootElementName);

        MemoryStream renamedXsdMemoryStream = new();
        xsdDocument.Save(renamedXsdMemoryStream, SaveOptions.DisableFormatting);
        renamedXsdMemoryStream.Position = 0;

        return renamedXsdMemoryStream;
    }

    private async Task SaveModelFilesFromXsd(
        IAppFiles files,
        string xsdFileNameWithExtension,
        MemoryStream xsdMemoryStream,
        JsonSchema jsonSchema,
        string serializedJsonContent
    )
    {
        // Everything that can fail is done before the first file is written, so that a schema which
        // cannot be converted all the way leaves the existing model files untouched.
        string schemaFileName = files.GetSchemaName(xsdFileNameWithExtension);
        ModelMetadata modelMetadata = GetModelMetadataForCsharpGeneration(serializedJsonContent, jsonSchema);
        string csharpModelName = modelMetadata.GetRootElement().TypeName;
        string csharpClasses = await GenerateCSharpClasses(files, modelMetadata);

        await files.SaveXsd(xsdMemoryStream, xsdFileNameWithExtension);
        await files.SaveJsonSchema(serializedJsonContent, schemaFileName);
        await files.SaveCSharpClasses(csharpClasses, schemaFileName);
        await UpdateApplicationMetadata(files, schemaFileName, csharpModelName);
    }

    private MemoryStream GetXsdMemoryStream(Stream xsdStream)
    {
        MemoryStream xsdMemoryStream = new MemoryStream();
        xsdStream.CopyTo(xsdMemoryStream);
        xsdMemoryStream.Position = 0;
        return xsdMemoryStream;
    }

    /// <inheritdoc/>
    public async Task<(string RelativePath, string JsonSchema)> CreateSchemaFromTemplate(
        IDataModelFiles files,
        string schemaAndModelName,
        string relativeDirectory = "",
        bool altinn2Compatible = false,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // In case of null being passed in we default it to an empty string as the default value
        // on the parameter does not apply if null is actually passed in.
        relativeDirectory ??= string.Empty;

        if (files is not IAppFiles app)
        {
            var uri = GetSchemaUri(
                files.EditingContext.Org,
                files.EditingContext.Repo,
                schemaAndModelName,
                relativeDirectory
            );
            JsonTemplate jsonTemplate = altinn2Compatible
                ? new SeresJsonTemplate(uri, schemaAndModelName)
                : new GeneralJsonTemplate(uri, schemaAndModelName);

            var jsonSchema = jsonTemplate.GetJsonString();

            var relativeFilePath = Path.ChangeExtension(
                Path.Combine(relativeDirectory, schemaAndModelName),
                ".schema.json"
            );
            await files.WriteTextByRelativePath(relativeFilePath, jsonSchema, true, cancellationToken);

            return (relativeFilePath, jsonSchema);
        }
        else
        {
            var modelFolder = files.GetRelativeModelFolder();
            var uri = GetSchemaUri(
                files.EditingContext.Org,
                files.EditingContext.Repo,
                schemaAndModelName,
                modelFolder
            );
            JsonTemplate jsonTemplate = altinn2Compatible
                ? new SeresJsonTemplate(uri, schemaAndModelName)
                : new GeneralJsonTemplate(uri, schemaAndModelName);

            var jsonSchema = jsonTemplate.GetJsonString();

            var relativePath = await files.SaveJsonSchema(jsonSchema, schemaAndModelName);

            await UpdateApplicationMetadata(app, schemaAndModelName, schemaAndModelName);

            return (relativePath, jsonSchema);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteSchema(
        IDataModelFiles files,
        string relativeFilePath,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (files is IAppFiles app)
        {
            var altinnCoreFile = files.GetAltinnCoreFileByRelativePath(relativeFilePath);
            var schemaFileName = files.GetSchemaName(relativeFilePath);

            bool isV9OrNewer = _appVersionService.IsV9App(files.EditingContext);
            await DeleteDatatypeFromApplicationMetadataAndLayoutSets(app, schemaFileName, isV9OrNewer);
            DeleteRelatedSchemaFiles(files, schemaFileName, altinnCoreFile.Directory);
        }
        else
        {
            files.DeleteFileByRelativePath(relativeFilePath);
        }
    }

    /// <summary>
    /// Gets the <see cref="Uri"/> to the schema within the repository.
    /// </summary>
    /// <param name="org">Organization owning the repository identified by it's short name.</param>
    /// <param name="repository">Repository name to search for schema files.</param>
    /// <param name="schemaFileName">The logical name of the schema ie. filename without extension.</param>
    /// <param name="relativePath">The relative path (from repository root) to where the schema should be stored.</param>
    /// <returns>Returns a resolvable uri to the location of the schema.</returns>
    public Uri GetSchemaUri(string org, string repository, string schemaFileName, string relativePath = "")
    {
        var baseUrl = _serviceRepositorySettings.RepositoryBaseURL;
        baseUrl = baseUrl.TrimEnd("/".ToCharArray());

        Uri schemaUri;

        if (string.IsNullOrEmpty(relativePath))
        {
            schemaUri = new Uri($"{baseUrl}/{org}/{repository}/{schemaFileName}.schema.json");
        }
        else
        {
            relativePath = relativePath.TrimEnd('/');
            relativePath = relativePath.TrimStart('/');
            schemaUri = new Uri($"{baseUrl}/{org}/{repository}/{relativePath}/{schemaFileName}.schema.json");
        }

        return schemaUri;
    }

    private JsonSchema GenerateJsonSchemaFromXsd(Stream xsdStream)
    {
        XmlSchema originalXsd;
        try
        {
            originalXsd = XmlSchema.Read(xsdStream, (_, _) => { });
        }
        catch (Exception ex)
        {
            List<string> customErrorMessages = new() { ex.Message };
            throw new InvalidXmlException("Could not read invalid xml", customErrorMessages);
        }
        JsonSchema convertedJsonSchema = _xmlSchemaToJsonSchemaConverter.Convert(originalXsd);

        return convertedJsonSchema;
    }

    private async Task<string> GenerateCSharpClasses(
        IAppFilesReader altinnAppGitRepository,
        ModelMetadata modelMetadata
    )
    {
        ApplicationMetadata applicationMetadata = await altinnAppGitRepository.GetApplicationMetadata();
        AltinnStudioSettings altinnStudioSettings = await altinnAppGitRepository.GetAltinnStudioSettings();

        return CreateCSharpClasses(modelMetadata, applicationMetadata, altinnStudioSettings.UseNullableReferenceTypes);
    }

    private string CreateCSharpClasses(
        ModelMetadata modelMetadata,
        ApplicationMetadata applicationMetadata,
        bool useNullableReferenceTypes
    )
    {
        string csharpModelName = modelMetadata.GetRootElement().TypeName;
        bool separateNamespace = NamespaceNeedsToBeSeparated(applicationMetadata, csharpModelName);

        return _modelMetadataToCsharpConverter.CreateModelFromMetadata(
            modelMetadata,
            separateNamespace,
            useNullableReferenceTypes
        );
    }

    private async Task UpdateApplicationMetadata(IAppFiles files, string schemaFileName, string csharpModelName)
    {
        ApplicationMetadata application = await files.GetApplicationMetadata();

        bool isV9OrNewer = _appVersionService.IsV9App(files.EditingContext);
        UpdateApplicationWithAppLogicModel(application, schemaFileName, csharpModelName, isV9OrNewer);

        await files.SaveApplicationMetadata(application);
    }

    /// <summary>
    /// Adds a new <see cref="Altinn.Platform.Storage.Interface.Models.DataType"/> to the <see cref="Application"/> metadata.
    /// This does not persist the object.
    /// </summary>
    /// <param name="application">The <see cref="Application"/> object to be updated.</param>
    /// <param name="dataTypeId">The id of the datatype to bed added.</param>
    /// <param name="csharpModelName">The name of the C# class of the data type.</param>
    /// <param name="isV9OrNewer">Whether the app uses the v9 app backend or newer.</param>
    private void UpdateApplicationWithAppLogicModel(
        ApplicationMetadata application,
        string dataTypeId,
        string csharpModelName,
        bool isV9OrNewer
    )
    {
        string classRef = GetFullTypeName(application, csharpModelName);

        if (application.DataTypes == null)
        {
            application.DataTypes = new List<DataType>();
        }

        DataType logicElement = application.DataTypes.SingleOrDefault(d => d.Id == dataTypeId);

        if (logicElement == null)
        {
            logicElement = new DataType
            {
                Id = dataTypeId,
                AllowedContentTypes = new List<string>() { "application/xml" },
                MaxCount = 1,
                MinCount = 1,
                AppLogic = new ApplicationLogic { AutoCreate = true, ClassRef = classRef },
            };
            if (!isV9OrNewer)
            {
                // V8 enables legacy PDF generation when this property is omitted. New apps generate PDFs
                // with a PDF service task instead.
#pragma warning disable CS0618 // Required by apps using the v8 runtime
                logicElement.EnablePdfCreation = false;
#pragma warning restore CS0618
            }
            application.DataTypes.Add(logicElement);
        }

        if (logicElement.AppLogic == null)
        {
            logicElement.AppLogic = new ApplicationLogic { AutoCreate = true, ClassRef = classRef };
        }

        if (logicElement.AppLogic.ClassRef != classRef)
        {
            logicElement.AppLogic.ClassRef = classRef;
        }
    }

    private static string SerializeJson(JsonSchema jsonSchema)
    {
        return JsonSerializer.Serialize(
            jsonSchema,
            new JsonSerializerOptions
            {
                Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Latin1Supplement),
                WriteIndented = true,
            }
        );
    }

    private static void DeleteRelatedSchemaFiles(IRepoFiles files, string schemaFileName, string directory)
    {
        foreach (string file in GetRelatedSchemaFiles(schemaFileName, directory))
        {
            files.DeleteFileByAbsolutePath(file);
        }
    }

    private static IEnumerable<string> GetRelatedSchemaFiles(string schemaFileName, string directory)
    {
        var xsdFile = Path.Combine(directory, $"{schemaFileName}.xsd");
        var jsonSchemaFile = Path.Combine(directory, $"{schemaFileName}.schema.json");
        var csharpModelFile = Path.Combine(directory, $"{schemaFileName}.cs");

        return new List<string>() { jsonSchemaFile, xsdFile, csharpModelFile };
    }

    private static async Task DeleteDatatypeFromApplicationMetadataAndLayoutSets(
        IAppFiles files,
        string id,
        bool isV9OrNewer
    )
    {
        var applicationMetadata = await files.GetApplicationMetadata();

        if (applicationMetadata.DataTypes != null)
        {
            DataType dataTypeToDelete = applicationMetadata.DataTypes.Find(m => m.Id == id);
            if (isV9OrNewer)
            {
                await ClearDefaultDataTypeFromLayoutSettings(files, id);
            }
            else if (files.AppUsesLayoutSets())
            {
                await ClearDataTypeFromLayoutSets(files, id);
            }
            applicationMetadata.DataTypes.Remove(dataTypeToDelete);
            await files.SaveApplicationMetadata(applicationMetadata);
        }
    }

    private static async Task ClearDataTypeFromLayoutSets(IAppFiles files, string id)
    {
        LayoutSets layoutSets = await files.GetLayoutSetsFile();
        layoutSets.Sets.FindAll(set => set.DataType == id).ForEach(set => set.DataType = null);
        await files.SaveLayoutSets(layoutSets);
    }

    private static async Task ClearDefaultDataTypeFromLayoutSettings(IAppFiles files, string id)
    {
        IEnumerable<string> uiFolders = await files.GetUiFolders();
        foreach (string layoutSetName in uiFolders)
        {
            LayoutSettings layoutSettings;
            try
            {
                layoutSettings = await files.GetLayoutSettings(layoutSetName);
            }
            catch (Exception e) when (e is FileNotFoundException or JsonException)
            {
                continue;
            }

            if (layoutSettings.DefaultDataType != id)
            {
                continue;
            }

            layoutSettings.DefaultDataType = null;
            await files.SaveLayoutSettings(layoutSetName, layoutSettings);
        }
    }

    private string GetFullTypeName(ApplicationMetadata application, string csharpModelName)
    {
        bool separateNamespace = NamespaceNeedsToBeSeparated(application, csharpModelName);
        return separateNamespace
            ? $"Altinn.App.Models.{csharpModelName}.{csharpModelName}"
            : $"Altinn.App.Models.{csharpModelName}";
    }

    private bool NamespaceNeedsToBeSeparated(ApplicationMetadata application, string csharpModelName)
    {
        return application.DataTypes.All(d => d.AppLogic?.ClassRef != $"Altinn.App.Models.{csharpModelName}");
    }

    public async Task<DataType> GetModelDataType(string org, string app, string modelId)
    {
        ApplicationMetadata applicationMetadata =
            await _applicationMetadataService.GetApplicationMetadataFromRepository(org, app);
        DataType dataType = applicationMetadata.DataTypes.Find((dataType) => dataType.Id == modelId);
        return dataType;
    }

    public async Task SetModelDataType(IAppFiles files, string modelId, DataType dataType)
    {
        if (dataType.Id != modelId)
        {
            throw new ArgumentException("Provided modelId does not match the DataType's Id");
        }
        ApplicationMetadata applicationMetadata = await files.GetApplicationMetadata();
        applicationMetadata.DataTypes.RemoveAll((dt) => dt.Id == dataType.Id);
        applicationMetadata.DataTypes.Add(dataType);
        await files.SaveApplicationMetadata(applicationMetadata);
    }
}
