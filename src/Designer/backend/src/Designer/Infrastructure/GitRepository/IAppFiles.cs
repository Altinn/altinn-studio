using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using LayoutSets = Altinn.Studio.Designer.Models.LayoutSets;
using TextResource = Altinn.Studio.Designer.Models.TextResource;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads and writes the files of an app's checkout.
/// </summary>
public interface IAppFiles : IAppFilesReader, IDataModelFiles
{
    /// <summary>
    /// Saves the application metadata file to disk.
    /// </summary>
    /// <param name="applicationMetadata">The updated application metadata to persist.</param>
    Task SaveApplicationMetadata(ApplicationMetadata applicationMetadata);

    /// <summary>
    /// Saves config.json file to disk.
    /// </summary>
    /// <param name="serviceConfiguration">The updated config to persist.</param>
    Task SaveAppMetadataConfig(ServiceConfiguration serviceConfiguration);

    /// <summary>
    /// Saves the generated C# classes for the application model to disk.
    /// </summary>
    /// <param name="csharpClasses">All C# classes that should be persisted (in one file).</param>
    /// <param name="modelName">The name of the model, will be used as filename.</param>
    Task SaveCSharpClasses(string csharpClasses, string modelName);

    /// <summary>
    /// Saves the Xsd to the disk.
    /// </summary>
    /// <param name="xsdMemoryStream">Stream representing the Xsd to be saved.</param>
    /// <param name="fileName">The filename of the file to be saved excluding path.</param>
    /// <returns>A string containing the relative path to the file saved.</returns>
    Task<string> SaveXsd(MemoryStream xsdMemoryStream, string fileName);

    /// <summary>
    /// Saves the text resources of a language.
    /// </summary>
    /// <param name="languageCode">The language.</param>
    /// <param name="jsonTexts">The texts.</param>
    Task SaveText(string languageCode, TextResource jsonTexts);

    /// <summary>
    /// Deletes the text resources of a language.
    /// </summary>
    /// <param name="languageCode">The language.</param>
    /// <returns>Whether there were any.</returns>
    bool DeleteText(string languageCode);

    /// <summary>
    /// The JSON schema of the layouts, in the version of the app.
    /// </summary>
    string LayoutSchemaUrl { get; }

    /// <summary>
    /// Makes the content of a layout without components. It writes nothing.
    /// </summary>
    JsonNode NewLayout();

    /// <summary>
    /// Makes the content of the Settings.json of a layout set with only the first layout. It writes nothing.
    /// </summary>
    JsonNode NewLayoutSettings();

    /// <summary>
    /// Applies the naming policy for new names to the layout set and layout a write would create, and
    /// allows writes to ones that already exist whatever they are called. Writes nothing.
    /// </summary>
    void EnsureLayoutWriteIsAllowed(string? layoutSetName, string layoutName);

    /// <summary>
    /// Applies the naming policy for new names to the layouts a request creates after deleting the given
    /// layouts, and to the UI folder they go in. A new name may not differ only in case from an existing
    /// name, because a case-insensitive file system would write it over that one. Writes nothing.
    /// </summary>
    void EnsureLayoutWritesAreAllowed(
        string? layoutSetName,
        IEnumerable<string> createdLayoutNames,
        IEnumerable<string> deletedLayoutNames
    );

    /// <summary>
    /// Saves layout file to specific layout set. If layout set is null
    /// it will be stored as if the app does not use layout sets, meaning under /App/ui/layouts/.
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="layoutFileName">The name of layout file</param>
    /// <param name="layout">The actual layout that is saved</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task SaveLayout(
        string? layoutSetName,
        string layoutFileName,
        JsonNode layout,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Saves a new layout.
    /// </summary>
    /// <param name="layoutSetId">The layout set.</param>
    /// <param name="pageId">The name of the layout.</param>
    /// <param name="altinnPageLayout">The content.</param>
    Task CreatePageLayoutFile(string layoutSetId, string pageId, AltinnPageLayout altinnPageLayout);

    /// <summary>
    /// Renames a layout.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="layoutName">The name it has.</param>
    /// <param name="newLayoutName">The name it gets.</param>
    void UpdateFormLayoutName(string? layoutSetName, string layoutName, string newLayoutName);

    /// <summary>
    /// Deletes a layout.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="layoutName">The name of the layout.</param>
    void DeleteLayout(string? layoutSetName, string layoutName);

    /// <summary>
    /// Saves the Settings.json for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="layoutSettings">The layout settings to be saved</param>
    /// <returns>The content of Settings.json</returns>
    Task SaveLayoutSettings(string? layoutSetName, JsonNode layoutSettings);

    /// <summary>
    /// Saves the Settings.json of a layout set.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="layoutSettings">The settings.</param>
    Task SaveLayoutSettings(string? layoutSetName, LayoutSettings layoutSettings);

    /// <summary>
    /// Saves layout-sets.json.
    /// </summary>
    /// <param name="layoutSets">The layout sets.</param>
    /// <exception cref="Exceptions.AppDevelopment.NoLayoutSetsFileFoundException">The app has no layout sets.</exception>
    Task SaveLayoutSets(LayoutSets layoutSets);

    /// <summary>
    /// Change name of layout set folder by moving the content to a new folder
    /// </summary>
    void ChangeLayoutSetFolderName(
        string oldLayoutSetName,
        string newLayoutSetName,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Delete layout set folder
    /// </summary>
    void DeleteLayoutSetFolder(string oldLayoutSetName, CancellationToken cancellationToken);

    /// <summary>
    /// Saves App/ui/Settings.json, which holds what all layout sets share.
    /// </summary>
    /// <param name="globalSettings">The settings.</param>
    Task SaveGlobalSettingsFile(UiSettings globalSettings);

    /// <summary>
    /// Saves the RuleHandler.js for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="ruleHandler">The layout settings to be saved</param>
    /// <returns>The content of Settings.json</returns>
    Task SaveRuleHandler(string? layoutSetName, string ruleHandler);

    /// <summary>
    /// Saves the RuleConfiguration.json for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="ruleConfiguration">The ruleConfiguration to be saved</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task SaveRuleConfiguration(
        string? layoutSetName,
        JsonNode ruleConfiguration,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Creates or overwrites the options list with the provided id.
    /// If the options list already exists, it will be overwritten.
    /// </summary>
    /// <param name="optionsListId">The name of the options list to create.</param>
    /// <param name="payload">The contents of the new options list as a string</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The new options list as a string.</returns>
    Task<string> CreateOrOverwriteOptionsList(
        string optionsListId,
        List<Option> payload,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Updates the ID of the option list by updating file name.
    /// </summary>
    /// <param name="oldOptionsListFileName">The file name of the option list to change filename of.</param>
    /// <param name="newOptionsListFileName">The new file name of the option list file.</param>
    void UpdateOptionsListId(string oldOptionsListFileName, string newOptionsListFileName);

    /// <summary>
    /// Deletes the option list with the provided id.
    /// </summary>
    /// <param name="optionsListId">The name of the option list to create.</param>
    void DeleteOptionsList(string optionsListId);

    /// <summary>
    /// Saves the process definition file on disk.
    /// </summary>
    /// <param name="file">Stream of the file to be saved.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task SaveProcessDefinitionFile(Stream file, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves the image to the disk.
    /// </summary>
    /// <param name="image">Stream representing the image to be saved.</param>
    /// <param name="imageFileName">The file name of the image to be saved.</param>
    /// <returns>A string containing the relative path to the file saved.</returns>
    Task<string> SaveImageAsMemoryStream(MemoryStream image, string imageFileName);

    /// <summary>
    /// Delete specified image from App/wwwroot folder of local repo
    /// </summary>
    /// <param name="imageFilePath">The file path of the image</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The image as stream</returns>
    Task DeleteImageByImageFilePath(string imageFilePath, CancellationToken cancellationToken = default);
}
