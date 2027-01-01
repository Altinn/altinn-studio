#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Studio.Common.Domain.App;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Exceptions.AppDevelopment;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using Altinn.Studio.Designer.TypedHttpClients.Exceptions;
using LibGit2Sharp;
using Microsoft.AspNetCore.Http;
using NuGet.Versioning;
using JsonSerializer = System.Text.Json.JsonSerializer;
using LayoutSets = Altinn.Studio.Designer.Models.LayoutSets;
using TextResource = Altinn.Studio.Designer.Models.TextResource;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Class representing an application specific git repository.
/// </summary>
/// <remarks>This class knows that the repository is an Altinn application and hence knows
/// about folders and file names and can map them to their respective models.
/// It should however, not have any business logic.</remarks>
public class AltinnAppGitRepository : DataModelGitRepository, IAppFiles
{
    private const string ConfigFolderPath = "App/config/";
    private const string OptionsFolderPath = "App/options/";
    private const string LayoutsFolderName = "App/ui/";
    private const string ImagesFolderName = "App/wwwroot/";
    private const string LayoutsInSetFolderName = "layouts/";
    private const string LanguageResourceFolderName = "texts/";
    private const string ProcessDefinitionFolderPath = "App/config/process/";

    private const string ServiceConfigFilename = "config.json";
    private const string SettingsFilename = "Settings.json";
    private const string AppMetadataFilename = "applicationmetadata.json";
    private const string LayoutSetsFilename = "layout-sets.json";
    private const string RuleHandlerFilename = "RuleHandler.js";
    private const string RuleConfigurationFilename = "RuleConfiguration.json";
    private const string ProcessDefinitionFilename = "process.bpmn";

    private static string ProcessDefinitionFilePath =>
        Path.Combine(ProcessDefinitionFolderPath, ProcessDefinitionFilename);

    private const string TextResourceFileNamePattern = "resource.??.json";

    public static readonly string InitialLayoutFileName = "Side1";

    private static readonly string[] s_appLibPackageNames = ["Altinn.App.Api", "Altinn.App.Api.Experimental"];

    // The app's project and the files MSBuild imports into it. The version is read often and repositories are on a
    // network disk, so it must not take a search of the whole repository.
    private static readonly string[] s_appLibVersionFiles =
    [
        "App/*.csproj",
        "App/" + AppPaths.BuildPropsName,
        "App/" + AppPaths.PackagesPropsName,
        AppPaths.BuildPropsName,
        AppPaths.PackagesPropsName,
    ];

    /// <inheritdoc/>
    public JsonNode NewLayout() =>
        new JsonObject
        {
            ["$schema"] = LayoutSchemaUrl,
            ["data"] = new JsonObject { ["layout"] = new JsonArray([]) },
        };

    /// <inheritdoc/>
    public JsonNode NewLayoutSettings() => NewLayoutSettings([InitialLayoutFileName]);

    private JsonObject NewLayoutSettings(IEnumerable<string> pageOrder) =>
        new()
        {
            ["$schema"] = LayoutSettingsSchemaUrl,
            ["pages"] = new JsonObject { ["order"] = new JsonArray([.. pageOrder]) },
        };

    /// <inheritdoc/>
    public string LayoutSchemaUrl => GetSchemaUrl("layout/layout.schema.v1.json");

    private string LayoutSettingsSchemaUrl => GetSchemaUrl("layout/layoutSettings.schema.v1.json");

    private string GetSchemaUrl(string schemaPath) =>
        GetAppLibVersion() is { Major: >= 9 } version
            ? $"https://altinn.studio/designer/app-dist/{version.ToNormalizedString()}/schemas/json/{schemaPath}"
            : $"https://altinncdn.no/schemas/json/{schemaPath}";

    private const string InvalidLayoutSetNameMessage = "Invalid layout set name.";
    private const string InvalidLayoutNameMessage = "Invalid layout name.";
    private const string UiFolderNameExistsMessage = "A UI folder with this name already exists.";
    private const string LayoutNameExistsMessage = "A layout with this name already exists.";
    private const string LayoutFileExtension = ".json";

    // Naming policy for new names only, so a repository authored outside Designer stays editable.
    private static readonly Regex s_allowedNewLayoutSetNameRegex = new(
        @"^[a-zA-Z0-9_\-]{2,28}$",
        RegexOptions.Compiled
    );
    private static readonly Regex s_allowedNewLayoutNameRegex = new(@"^[a-zA-Z0-9_\-]{1,128}$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnAppGitRepository"/> class.
    /// </summary>
    /// <param name="org">Organization owning the repository identified by it's short name.</param>
    /// <param name="repository">Repository name to search for schema files.</param>
    /// <param name="developer">Developer that is working on the repository.</param>
    /// <param name="repositoriesRootDirectory">Base path (full) for where the repository resides on-disk.</param>
    /// <param name="repositoryDirectory">Full path to the root directory of this repository on-disk.</param>
    public AltinnAppGitRepository(
        string org,
        string repository,
        string developer,
        string repositoriesRootDirectory,
        string repositoryDirectory
    )
        : base(org, repository, developer, repositoriesRootDirectory, repositoryDirectory) { }

    /// <inheritdoc/>
    public async Task<ApplicationMetadata> GetApplicationMetadata(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string appMetadataRelativeFilePath = Path.Combine(ConfigFolderPath, AppMetadataFilename);
        string fileContent = await ReadTextByRelativePath(appMetadataRelativeFilePath, cancellationToken);
        ApplicationMetadata applicationMetaData = JsonSerializer.Deserialize<ApplicationMetadata>(
            fileContent,
            s_jsonOptions
        );

        return applicationMetaData;
    }

    /// <summary>
    /// Serializes the application metadata to the text of <c>applicationmetadata.json</c>.
    /// </summary>
    public static string SerializeApplicationMetadata(ApplicationMetadata applicationMetadata)
    {
        return JsonSerializer.Serialize(applicationMetadata, s_jsonOptions);
    }

    /// <inheritdoc/>
    public async Task<ServiceConfiguration> GetServiceConfiguration(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string serviceConfigRelativeFilePath = ServiceConfigFilename;

        string fileContent = await ReadTextByRelativePath(serviceConfigRelativeFilePath, cancellationToken);

        ServiceConfiguration serviceConfig = JsonSerializer.Deserialize<ServiceConfiguration>(
            fileContent,
            s_jsonOptions
        );
        return serviceConfig;
    }

    /// <inheritdoc/>
    public bool ServiceConfigExists()
    {
        return FileExistsByRelativePath(ServiceConfigFilename);
    }

    /// <inheritdoc/>
    public bool ApplicationMetadataExists()
    {
        string appMetadataRelativeFilePath = Path.Combine(ConfigFolderPath, AppMetadataFilename);
        return FileExistsByRelativePath(appMetadataRelativeFilePath);
    }

    /// <inheritdoc/>
    public async Task SaveApplicationMetadata(ApplicationMetadata applicationMetadata)
    {
        string metadataAsJson = SerializeApplicationMetadata(applicationMetadata);
        string appMetadataRelativeFilePath = Path.Combine(ConfigFolderPath, AppMetadataFilename);
        await WriteTextByRelativePath(appMetadataRelativeFilePath, metadataAsJson, true);
    }

    /// <inheritdoc/>
    public async Task SaveAppMetadataConfig(ServiceConfiguration serviceConfiguration)
    {
        string config = JsonSerializer.Serialize(serviceConfiguration, s_jsonOptions);
        string configRelativeFilePath = Path.Combine(ServiceConfigFilename);
        await WriteTextByRelativePath(configRelativeFilePath, config, true);
    }

    /// <inheritdoc/>
    public async Task<ServiceConfiguration> GetAppMetadataConfig()
    {
        string serviceConfigFilePath = Path.Combine(ServiceConfigFilename);
        if (!FileExistsByRelativePath(serviceConfigFilePath))
        {
            throw new FileNotFoundException("Config file not found.");
        }
        string fileContent = await ReadTextByRelativePath(serviceConfigFilePath);
        ServiceConfiguration config = JsonSerializer.Deserialize<ServiceConfiguration>(fileContent, s_jsonOptions);
        return config;
    }

    /// <inheritdoc/>
    public async Task SaveCSharpClasses(string csharpClasses, string modelName)
    {
        string csharpModelRelativeFilePath = Path.Combine(ModelFolderPath, $"{modelName}.cs");
        await WriteTextByRelativePath(csharpModelRelativeFilePath, csharpClasses, true);
    }

    /// <inheritdoc/>
    public async Task<string> SaveImageAsMemoryStream(MemoryStream image, string imageFileName)
    {
        string filePath = Path.Combine(ImagesFolderName, imageFileName);
        image.Position = 0;
        await WriteStreamByRelativePath(filePath, image, true);
        image.Position = 0;

        return filePath;
    }

    /// <inheritdoc/>
    public List<string> GetLanguages()
    {
        string pathToTexts = GetPathToTexts();
        if (!DirectoryExistsByRelativePath(pathToTexts))
        {
            return [];
        }

        List<string> languages = [];
        string[] directoryFiles = GetFilesByRelativeDirectory(pathToTexts, TextResourceFileNamePattern);
        foreach (string directoryFile in directoryFiles)
        {
            string fileName = Path.GetFileName(directoryFile);
            string[] nameParts = fileName.Split('.');
            string languageCode = nameParts[1];
            languages.Add(languageCode);
            languages.Sort(StringComparer.Ordinal);
        }

        return languages;
    }

    /// <inheritdoc/>
    public async Task<TextResource> GetText(string language, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string resourcePath = GetPathToJsonTextsFile($"resource.{language}.json");
        if (!FileExistsByRelativePath(resourcePath))
        {
            throw new NotFoundException("Text resource file not found.");
        }
        string fileContent = await ReadTextByRelativePath(resourcePath, cancellationToken);
        TextResource textResource = JsonSerializer.Deserialize<TextResource>(fileContent, s_jsonOptions);

        return textResource;
    }

    /// <inheritdoc/>
    public async Task SaveText(string languageCode, TextResource jsonTexts)
    {
        string fileName = $"resource.{languageCode}.json";
        string textsFileRelativeFilePath = GetPathToJsonTextsFile(fileName);
        string texts = JsonSerializer.Serialize(jsonTexts, s_jsonOptions);
        await WriteTextByRelativePath(textsFileRelativeFilePath, texts, createDirectory: true);
    }

    /// <inheritdoc/>
    public bool DeleteText(string languageCode)
    {
        string textsFilePath = GetPathToJsonTextsFile($"resource.{languageCode.AsFileName()}.json");
        if (!FileExistsByRelativePath(textsFilePath))
        {
            return false;
        }

        DeleteFileByRelativePath(textsFilePath);
        return true;
    }

    /// <inheritdoc/>
    public async Task CreatePageLayoutFile(string layoutSetId, string pageId, AltinnPageLayout altinnPageLayout)
    {
        string layoutFilePath = GetPathToLayoutFile(layoutSetId, pageId);
        EnsureLayoutWriteIsAllowed(layoutSetId, pageId);
        await WriteObjectByRelativePath(layoutFilePath, altinnPageLayout.Structure, createDirectory: true);
    }

    /// <inheritdoc/>
    public async Task<Dictionary<string, JsonNode>> GetFormLayouts(
        string layoutSetName,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, JsonNode> formLayouts = new();
        string[] layoutNames = GetLayoutNames(layoutSetName);
        foreach (string layoutFileName in layoutNames)
        {
            string layoutName = layoutFileName.Replace(".json", "");
            JsonNode layout = await GetLayout(layoutSetName, layoutName, cancellationToken);
            formLayouts[layoutName] = layout;
        }

        return formLayouts;
    }

    /// <inheritdoc/>
    public async Task<JsonNode> GetLayout(
        string layoutSetName,
        string layoutName,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string layoutFilePath = GetPathToLayoutFile(layoutSetName, layoutName);
        string fileContent = await ReadTextByRelativePath(layoutFilePath, cancellationToken);
        return JsonNode.Parse(fileContent);
    }

    /// <inheritdoc/>
    public void DeleteLayout(string layoutSetName, string layoutName)
    {
        string layoutFilePath = GetPathToLayoutFile(layoutSetName, layoutName);
        if (!FileExistsByRelativePath(layoutFilePath))
        {
            throw new FileNotFoundException("Layout was not found or has already been deleted");
        }
        DeleteFileByRelativePath(layoutFilePath);
    }

    /// <inheritdoc/>
    public string[] GetLayoutSetNames()
    {
        string layoutSetsRelativePath = Path.Combine(LayoutsFolderName);
        string[] layoutSetNames = GetDirectoriesByRelativeDirectory(layoutSetsRelativePath);

        return layoutSetNames;
    }

    /// <inheritdoc/>
    public void ChangeLayoutSetFolderName(
        string oldLayoutSetName,
        string newLayoutSetName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string currentDirectoryPath = GetPathToLayoutSet(oldLayoutSetName, true);
        string newDirectoryPath = GetPathToLayoutSet(newLayoutSetName, true);
        MoveDirectoryByRelativePath(currentDirectoryPath, newDirectoryPath);
    }

    /// <inheritdoc/>
    public void DeleteLayoutSetFolder(string oldLayoutSetName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string relativePath = GetPathToLayoutSet(oldLayoutSetName, true);
        if (DirectoryExistsByRelativePath(relativePath))
        {
            string absolutePath = GetAbsoluteFileOrDirectoryPathSanitized(relativePath);
            Directory.Delete(absolutePath, true);
        }
    }

    /// <inheritdoc/>
    public bool AppUsesLayoutSets()
    {
        string layoutSetJsonFilePath = Path.Combine(LayoutsFolderName, "layout-sets.json");

        return FileExistsByRelativePath(layoutSetJsonFilePath);
    }

    /// <inheritdoc/>
    public SemanticVersion GetAppLibVersion()
    {
        if (!DirectoryExistsByRelativePath("App"))
        {
            return null;
        }

        return FindFiles(["App/*.csproj"], recursive: false)
                .Select(file =>
                    PackageVersionHelper.TryGetPackageVersionFromCsprojFile(
                        file,
                        s_appLibPackageNames,
                        out SemanticVersion version
                    )
                        ? version
                        : null
                )
                .FirstOrDefault(v => v is not null)
            ?? ResolveAppLibVersion();
    }

    // Resolves a version that no project file states, such as one from Directory.Packages.props or a property.
    private SemanticVersion ResolveAppLibVersion()
    {
        var reader = new AppDescriptionReader();
        foreach (string file in FindFiles(s_appLibVersionFiles, recursive: false))
        {
            string relativePath = Path.GetRelativePath(RepositoryDirectory, file)
                .Replace(Path.DirectorySeparatorChar, '/');
            if (AppPath.TryParse(relativePath, out AppPath path) && reader.Needs(path))
            {
                reader.Read(path, File.ReadAllBytes(file));
            }
        }

        FormsAppLibrary library = reader.Build() switch
        {
            AppDescription.FormsApp.LibraryV8OrEarlier app => app.Library,
            AppDescription.FormsApp.LibraryV9OrLater app => app.Library,
            _ => null,
        };
        return SemanticVersion.TryParse(library?.SemanticVersion?.Value, out SemanticVersion version) ? version : null;
    }

    /// <inheritdoc/>
    public string[] GetLayoutNames(string layoutSetName)
    {
        EnsureSafeLayoutSetName(layoutSetName);
        if (!string.IsNullOrEmpty(layoutSetName) && !LayoutSetFolderExistsByExactName(layoutSetName))
        {
            throw new FileNotFoundException("The layout set does not exist.");
        }
        string layoutsFolderPath = GetPathToLayoutSet(layoutSetName);
        if (!DirectoryExistsByRelativePath(layoutsFolderPath))
        {
            return [];
        }
        return [.. GetFilesByRelativeDirectory(layoutsFolderPath).Select(Path.GetFileNameWithoutExtension)];
    }

    /// <inheritdoc/>
    public async Task<LayoutSettings> GetLayoutSettings(
        string layoutSetName,
        CancellationToken cancellationToken = default
    )
    {
        string layoutSettingsPath = GetPathToLayoutSettings(layoutSetName);
        if (!FileExistsByRelativePath(layoutSettingsPath))
        {
            throw new FileNotFoundException("Layout settings file not found.");
        }
        string fileContent = await ReadTextByRelativePath(layoutSettingsPath, cancellationToken);
        LayoutSettings layoutSettings = JsonSerializer.Deserialize<LayoutSettings>(fileContent, s_jsonOptions);
        return layoutSettings;
    }

    /// <inheritdoc/>
    public async Task<LayoutSettings> GetLayoutSettingsOrDefault(
        string layoutSetName,
        CancellationToken cancellationToken = default
    ) =>
        (await GetLayoutSettingsJsonOrDefault(layoutSetName, cancellationToken)).Deserialize<LayoutSettings>(
            s_jsonOptions
        );

    /// <inheritdoc/>
    public async Task<JsonNode> GetLayoutSettingsJsonOrDefault(
        string layoutSetName,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        string layoutSettingsPath = GetPathToLayoutSettings(layoutSetName);
        if (FileExistsByRelativePath(layoutSettingsPath))
        {
            return JsonNode.Parse(await ReadTextByRelativePath(layoutSettingsPath, cancellationToken));
        }

        if (!DirectoryExistsByRelativePath(Path.GetDirectoryName(layoutSettingsPath)))
        {
            throw new FileNotFoundException("The app has no folder for the layout settings.");
        }

        return NewLayoutSettings(GetLayoutNames(layoutSetName).Select(name => name.Replace(".json", "")));
    }

    /// <inheritdoc/>
    public async Task SaveLayoutSettings(string layoutSetName, JsonNode layoutSettings)
    {
        string layoutSettingsPath = GetPathToLayoutSettings(layoutSetName);
        string serializedLayoutSettings = layoutSettings.ToJsonString(s_jsonOptions);
        await WriteTextByRelativePath(layoutSettingsPath, serializedLayoutSettings);
    }

    /// <inheritdoc/>
    public async Task SaveLayoutSettings(string layoutSetName, LayoutSettings layoutSettings)
    {
        string layoutSettingsPath = GetPathToLayoutSettings(layoutSetName);
        string serializedLayoutSettings = JsonSerializer.Serialize<LayoutSettings>(layoutSettings, s_jsonOptions);
        await WriteTextByRelativePath(layoutSettingsPath, serializedLayoutSettings);
    }

    /// <inheritdoc/>
    public async Task SaveLayout(
        string layoutSetName,
        string layoutFileName,
        JsonNode layout,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string layoutFilePath = GetPathToLayoutFile(layoutSetName, layoutFileName);
        EnsureLayoutWriteIsAllowed(layoutSetName, layoutFileName);
        string serializedLayout = layout.ToJsonString(s_jsonOptions);
        await WriteTextByRelativePath(layoutFilePath, serializedLayout, true, cancellationToken);
    }

    /// <inheritdoc/>
    public void UpdateFormLayoutName(string layoutSetName, string layoutName, string newLayoutName)
    {
        string currentFilePath = GetPathToLayoutFile(layoutSetName, layoutName);
        EnsureAllowedNewLayoutName(newLayoutName);
        // Renaming a layout to itself in another case is allowed; taking another layout's name in any case is not.
        if (
            GetLayoutFileNames(layoutSetName)
                .Any(existing =>
                    !string.Equals(existing, layoutName, StringComparison.Ordinal)
                    && string.Equals(existing, newLayoutName, StringComparison.OrdinalIgnoreCase)
                )
        )
        {
            throw new BadHttpRequestException(LayoutNameExistsMessage);
        }
        string newFilePath = GetPathToLayoutFile(layoutSetName, newLayoutName);
        MoveFileByRelativePath(currentFilePath, newFilePath, newLayoutName);
    }

    /// <inheritdoc/>
    public async Task<LayoutSets> GetLayoutSetsFile(CancellationToken cancellationToken = default)
    {
        if (AppUsesLayoutSets())
        {
            string layoutSetsFilePath = GetPathToLayoutSetsFile();
            cancellationToken.ThrowIfCancellationRequested();
            string fileContent = await ReadTextByRelativePath(layoutSetsFilePath, cancellationToken);
            LayoutSets layoutSetsFile = JsonSerializer.Deserialize<LayoutSets>(fileContent, s_jsonOptions);
            return layoutSetsFile;
        }

        throw new NoLayoutSetsFileFoundException("No layout set was found for this app");
    }

    /// <inheritdoc/>
    public async Task SaveLayoutSets(LayoutSets layoutSets)
    {
        if (AppUsesLayoutSets())
        {
            string layoutSetsFilePath = GetPathToLayoutSetsFile();
            string layoutSetsString = JsonSerializer.Serialize(layoutSets, s_jsonOptions);
            await WriteTextByRelativePath(layoutSetsFilePath, layoutSetsString);
        }
        else
        {
            throw new NoLayoutSetsFileFoundException("No layout set was found for this app.");
        }
    }

    /// <inheritdoc/>
    public Task<IEnumerable<string>> GetUiFolders(CancellationToken cancellationToken = default)
    {
        string uiPath = LayoutsFolderName;

        cancellationToken.ThrowIfCancellationRequested();

        if (!DirectoryExistsByRelativePath(uiPath))
        {
            throw new NotFoundException("No UI folder was found for this app");
        }

        // The UI folder should only contain folders for layout sets, so we return the folder names
        IEnumerable<string> folders = GetDirectoriesByRelativeDirectory(uiPath).Select(Path.GetFileName);
        return Task.FromResult(folders);
    }

    /// <inheritdoc/>
    public async Task<UiSettings> GetGlobalSettingsFile(CancellationToken cancellationToken = default)
    {
        string globalSettingsFilePath = GetPathToGlobalSettingsFile();
        cancellationToken.ThrowIfCancellationRequested();
        if (!FileExistsByRelativePath(globalSettingsFilePath))
        {
            return null;
        }
        string fileContent = await ReadTextByRelativePath(globalSettingsFilePath, cancellationToken);
        UiSettings globalSettingsFile = JsonSerializer.Deserialize<UiSettings>(fileContent, s_jsonOptions);
        return globalSettingsFile;
    }

    /// <inheritdoc/>
    public async Task SaveGlobalSettingsFile(UiSettings globalSettings)
    {
        string globalSettingsFilePath = GetPathToGlobalSettingsFile();
        string globalSettingsString = JsonSerializer.Serialize(globalSettings, s_jsonOptions);
        await WriteTextByRelativePath(globalSettingsFilePath, globalSettingsString);
    }

    /// <inheritdoc/>
    public async Task SaveRuleHandler(string layoutSetName, string ruleHandler)
    {
        string ruleHandlerPath = GetPathToRuleHandler(layoutSetName);
        await WriteTextByRelativePath(ruleHandlerPath, ruleHandler);
    }

    /// <inheritdoc/>
    public async Task<string> GetRuleHandler(string layoutSetName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string ruleHandlerPath = GetPathToRuleHandler(layoutSetName);
        if (FileExistsByRelativePath(ruleHandlerPath))
        {
            string ruleHandler = await ReadTextByRelativePath(ruleHandlerPath, cancellationToken);
            return ruleHandler;
        }

        throw new FileNotFoundException("Rule handler not found.");
    }

    /// <inheritdoc/>
    public async Task SaveRuleConfiguration(
        string layoutSetName,
        JsonNode ruleConfiguration,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string ruleConfigurationPath = GetPathToRuleConfiguration(layoutSetName);
        string serializedRuleConfiguration = ruleConfiguration.ToJsonString(s_jsonOptions);
        await WriteTextByRelativePath(
            ruleConfigurationPath,
            serializedRuleConfiguration,
            cancellationToken: cancellationToken
        );
    }

    /// <inheritdoc/>
    public async Task<string> GetRuleConfiguration(string layoutSetName, CancellationToken cancellationToken = default)
    {
        string ruleConfigurationPath = GetPathToRuleConfiguration(layoutSetName);
        if (!FileExistsByRelativePath(ruleConfigurationPath))
        {
            throw new FileNotFoundException("Rule configuration not found.");
        }

        string content = await ReadTextByRelativePath(ruleConfigurationPath, cancellationToken);
        JsonNode ruleConfiguration = JsonNode.Parse(content);
        return ruleConfiguration?["data"] is null
            ? new JsonObject { ["data"] = ruleConfiguration }.ToJsonString()
            : content;
    }

    /// <inheritdoc/>
    public string[] GetOptionsListIds()
    {
        if (!DirectoryExistsByRelativePath(OptionsFolderPath))
        {
            return [];
        }

        string[] fileNames = GetFilesByRelativeDirectoryAscSorted(OptionsFolderPath, "*.json");
        IEnumerable<string> optionsListIds = fileNames.Select(Path.GetFileNameWithoutExtension);
        return optionsListIds.ToArray();
    }

    /// <inheritdoc/>
    public async Task<string> GetOptionsList(string optionsListId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string optionsFilePath = Path.Combine(OptionsFolderPath, $"{optionsListId}.json");
        if (!FileExistsByRelativePath(optionsFilePath))
        {
            throw new NotFoundException($"Options file {optionsListId}.json was not found.");
        }
        string fileContent = await ReadTextByRelativePath(optionsFilePath, cancellationToken);

        return fileContent;
    }

    /// <inheritdoc/>
    public async Task<string> CreateOrOverwriteOptionsList(
        string optionsListId,
        List<Option> payload,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var serializeOptions = new JsonSerializerOptions { WriteIndented = true };
        string payloadString = JsonSerializer.Serialize(payload, serializeOptions);

        string optionsFilePath = Path.Combine(OptionsFolderPath, $"{optionsListId}.json");
        await WriteTextByRelativePath(optionsFilePath, payloadString, true, cancellationToken);
        string fileContent = await ReadTextByRelativePath(optionsFilePath, cancellationToken);

        return fileContent;
    }

    /// <inheritdoc/>
    public void DeleteOptionsList(string optionsListId)
    {
        string optionsFilePath = Path.Combine(OptionsFolderPath, $"{optionsListId}.json");
        if (!FileExistsByRelativePath(optionsFilePath))
        {
            throw new NotFoundException($"Options file {optionsListId}.json was not found.");
        }

        DeleteFileByRelativePath(optionsFilePath);
    }

    /// <inheritdoc/>
    public void UpdateOptionsListId(string oldOptionsListFileName, string newOptionsListFileName)
    {
        string currentFilePath = Path.Combine(OptionsFolderPath, oldOptionsListFileName);
        string newFilePath = Path.Combine(OptionsFolderPath, newOptionsListFileName);
        MoveFileByRelativePath(currentFilePath, newFilePath, newOptionsListFileName);
    }

    /// <inheritdoc/>
    public async Task SaveProcessDefinitionFile(Stream file, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (file.Length > 1000_000)
        {
            throw new ArgumentException("Bpmn file is too large");
        }
        await Guard.AssertValidXmlStreamAndRewindAsync(file);

        await WriteStreamByRelativePath(ProcessDefinitionFilePath, file, true, cancellationToken);
    }

    /// <inheritdoc/>
    public Stream GetProcessDefinitionFile()
    {
        if (!FileExistsByRelativePath(ProcessDefinitionFilePath))
        {
            throw new NotFoundHttpRequestException("Bpmn file not found.");
        }

        // A copy in memory, so a caller that keeps the stream, such as a response being sent, does not keep the file
        // open while a save replaces it.
        using Stream processDefinitionFile = OpenStreamByRelativePath(ProcessDefinitionFilePath);
        MemoryStream processDefinition = new();
        processDefinitionFile.CopyTo(processDefinition);
        processDefinition.Position = 0;
        return processDefinition;
    }

    /// <inheritdoc/>
    public Definitions GetProcessDefinitions()
    {
        using Stream processDefinitionStream = GetProcessDefinitionFile();
        XmlSerializer serializer = new(typeof(Definitions));
        Definitions definitions = (Definitions)serializer.Deserialize(processDefinitionStream);

        return definitions;
    }

    /// <inheritdoc/>
    public bool DoesImageExist(string imageFilePath)
    {
        return FileExistsByRelativePath(GetPathToImage(imageFilePath));
    }

    /// <inheritdoc/>
    public Task DeleteImageByImageFilePath(string imageFilePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string imagePath = GetPathToImage(imageFilePath);
        DeleteFileByRelativePath(imagePath);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public List<string> GetAllImageFileNames()
    {
        List<string> allFilePaths = new List<string>();
        if (!DirectoryExistsByRelativePath(ImagesFolderName))
        {
            return allFilePaths;
        }

        // Make sure to sync this list of fileExtensions in frontend if changed until the below issue is done:
        // ISSUE: https://github.com/Altinn/altinn-studio/issues/13649
        string[] allowedExtensions =
        {
            ".png",
            ".jpg",
            ".jpeg",
            ".svg",
            ".gif",
            ".bmp",
            ".webp",
            ".tiff",
            ".ico",
            ".heif",
            ".heic",
        };

        IEnumerable<string> files = GetFilesByRelativeDirectory(ImagesFolderName, "*.*", true)
            .Where(file => allowedExtensions.Contains(Path.GetExtension(file).ToLower()))
            .Select(file => Path.GetRelativePath(GetAbsoluteFileOrDirectoryPathSanitized(ImagesFolderName), file));

        allFilePaths.AddRange(files);

        return allFilePaths;
    }

    private static string GetPathToTexts()
    {
        return Path.Combine(ConfigFolderPath, LanguageResourceFolderName);
    }

    private static string GetPathToImage(string imageFilePath)
    {
        return Path.Combine(ImagesFolderName, imageFilePath);
    }

    private static string GetPathToJsonTextsFile(string fileName)
    {
        return string.IsNullOrEmpty(fileName)
            ? Path.Combine(ConfigFolderPath, LanguageResourceFolderName)
            : Path.Combine(ConfigFolderPath, LanguageResourceFolderName, fileName);
    }

    /// <summary>
    /// Verifies that a layout set name is safe to use as a path segment. An empty name means the app does
    /// not use layout sets.
    /// </summary>
    private static string EnsureSafeLayoutSetName(string layoutSetName)
    {
        if (string.IsNullOrEmpty(layoutSetName))
        {
            return layoutSetName;
        }
        if (!Guard.IsSafePathSegment(layoutSetName))
        {
            throw new BadHttpRequestException(InvalidLayoutSetNameMessage);
        }
        return layoutSetName;
    }

    /// <summary>
    /// Verifies that a layout name is safe to use as a path segment.
    /// </summary>
    private static string EnsureSafeLayoutName(string layoutName)
    {
        if (!Guard.IsSafePathSegment(layoutName))
        {
            throw new BadHttpRequestException(InvalidLayoutNameMessage);
        }
        return layoutName;
    }

    /// <summary>
    /// Verifies that a new layout set name follows the naming policy for new names.
    /// </summary>
    private static void EnsureAllowedNewLayoutSetName(string layoutSetName)
    {
        EnsureSafeLayoutSetName(layoutSetName);
        if (string.IsNullOrEmpty(layoutSetName) || !s_allowedNewLayoutSetNameRegex.IsMatch(layoutSetName))
        {
            throw new BadHttpRequestException(InvalidLayoutSetNameMessage);
        }
    }

    /// <summary>
    /// Verifies that a new layout name follows the naming policy for new names.
    /// </summary>
    private static void EnsureAllowedNewLayoutName(string layoutName)
    {
        EnsureSafeLayoutName(layoutName);
        if (!s_allowedNewLayoutNameRegex.IsMatch(layoutName))
        {
            throw new BadHttpRequestException(InvalidLayoutNameMessage);
        }
    }

    /// <inheritdoc/>
    public void EnsureLayoutWriteIsAllowed(string layoutSetName, string layoutName) =>
        EnsureLayoutWritesAreAllowed(layoutSetName, [layoutName], []);

    /// <inheritdoc/>
    public void EnsureLayoutWritesAreAllowed(
        string layoutSetName,
        IEnumerable<string> createdLayoutNames,
        IEnumerable<string> deletedLayoutNames
    )
    {
        if (!string.IsNullOrEmpty(layoutSetName) && !LayoutSetFolderExistsByExactName(layoutSetName))
        {
            EnsureAllowedNewLayoutSetName(layoutSetName);
            if (GetLayoutSetFolderNames().Contains(layoutSetName, StringComparer.OrdinalIgnoreCase))
            {
                throw new BadHttpRequestException(UiFolderNameExistsMessage);
            }
        }
        List<string> layoutNames = GetLayoutFileNames(layoutSetName)
            .Except(deletedLayoutNames, StringComparer.Ordinal)
            .ToList();
        foreach (string layoutName in createdLayoutNames)
        {
            if (layoutNames.Contains(layoutName, StringComparer.Ordinal))
            {
                continue;
            }
            EnsureAllowedNewLayoutName(layoutName);
            if (layoutNames.Contains(layoutName, StringComparer.OrdinalIgnoreCase))
            {
                throw new BadHttpRequestException(LayoutNameExistsMessage);
            }
            layoutNames.Add(layoutName);
        }
    }

    /// <inheritdoc/>
    public bool LayoutSetFolderExistsByExactName(string layoutSetName) =>
        GetLayoutSetFolderNames().Contains(layoutSetName, StringComparer.Ordinal);

    /// <inheritdoc/>
    public bool LayoutFileExistsByExactName(string layoutSetName, string layoutName) =>
        GetLayoutFileNames(layoutSetName).Contains(layoutName, StringComparer.Ordinal);

    private string[] GetLayoutSetFolderNames() =>
        DirectoryExistsByRelativePath(LayoutsFolderName) ? GetDirectoriesByRelativeDirectory(LayoutsFolderName) : [];

    /// <summary>
    /// Lists the layouts in the layout set by the exact names of their files, without the extension.
    /// </summary>
    private IEnumerable<string> GetLayoutFileNames(string layoutSetName)
    {
        string layoutsFolderPath = GetPathToLayoutSet(layoutSetName);
        if (!DirectoryExistsByRelativePath(layoutsFolderPath))
        {
            return [];
        }
        return GetFilesByRelativeDirectory(layoutsFolderPath)
            .Select(Path.GetFileName)
            .Where(fileName => fileName.EndsWith(LayoutFileExtension, StringComparison.OrdinalIgnoreCase))
            .Select(fileName => fileName[..^LayoutFileExtension.Length]);
    }

    // can be null if app does not use layout set
    private static string GetPathToLayoutSet(string layoutSetName, bool excludeLayoutsFolderName = false)
    {
        layoutSetName = EnsureSafeLayoutSetName(layoutSetName);
        var layoutFolderName = excludeLayoutsFolderName ? string.Empty : LayoutsInSetFolderName;
        return string.IsNullOrEmpty(layoutSetName)
            ? Path.Combine(LayoutsFolderName, layoutFolderName)
            : Path.Combine(LayoutsFolderName, layoutSetName, layoutFolderName);
    }

    // can be null if app does not use layout set
    private static string GetPathToLayoutFile(string layoutSetName, string layoutName)
    {
        layoutSetName = EnsureSafeLayoutSetName(layoutSetName);
        layoutName = EnsureSafeLayoutName(layoutName);
        return string.IsNullOrEmpty(layoutSetName)
            ? Path.Combine(LayoutsFolderName, LayoutsInSetFolderName, $"{layoutName}.json")
            : Path.Combine(LayoutsFolderName, layoutSetName, LayoutsInSetFolderName, $"{layoutName}.json");
    }

    // can be null if app does not use layout set
    private static string GetPathToLayoutSettings(string layoutSetName)
    {
        layoutSetName = EnsureSafeLayoutSetName(layoutSetName);
        return string.IsNullOrEmpty(layoutSetName)
            ? Path.Combine(LayoutsFolderName, SettingsFilename)
            : Path.Combine(LayoutsFolderName, layoutSetName, SettingsFilename);
    }

    private static string GetPathToLayoutSetsFile()
    {
        return Path.Combine(LayoutsFolderName, LayoutSetsFilename);
    }

    private static string GetPathToGlobalSettingsFile()
    {
        return Path.Combine(LayoutsFolderName, SettingsFilename);
    }

    private static string GetPathToRuleHandler(string layoutSetName)
    {
        layoutSetName = EnsureSafeLayoutSetName(layoutSetName);
        return string.IsNullOrEmpty(layoutSetName)
            ? Path.Combine(LayoutsFolderName, RuleHandlerFilename)
            : Path.Combine(LayoutsFolderName, layoutSetName, RuleHandlerFilename);
    }

    private static string GetPathToRuleConfiguration(string layoutSetName)
    {
        layoutSetName = EnsureSafeLayoutSetName(layoutSetName);
        return string.IsNullOrEmpty(layoutSetName)
            ? Path.Combine(LayoutsFolderName, RuleConfigurationFilename)
            : Path.Combine(LayoutsFolderName, layoutSetName, RuleConfigurationFilename);
    }
}
