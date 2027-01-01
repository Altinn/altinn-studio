using System.Collections.Generic;
using System.IO;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.App;
using NuGet.Versioning;
using LayoutSets = Altinn.Studio.Designer.Models.LayoutSets;
using TextResource = Altinn.Studio.Designer.Models.TextResource;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Reads the files of an app's checkout.
/// </summary>
public interface IAppFilesReader : IDataModelFilesReader
{
    /// <summary>
    /// Gets the application metadata.
    /// </summary>
    Task<ApplicationMetadata> GetApplicationMetadata(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the app has an applicationmetadata.json.
    /// </summary>
    bool ApplicationMetadataExists();

    /// <summary>
    /// Gets config.json.
    /// </summary>
    Task<ServiceConfiguration> GetServiceConfiguration(CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the app has a config.json.
    /// </summary>
    bool ServiceConfigExists();

    /// <summary>
    /// Gets config.json.
    /// </summary>
    /// <exception cref="FileNotFoundException">The app has no config.json.</exception>
    Task<ServiceConfiguration> GetAppMetadataConfig();

    /// <summary>Returns the app's Altinn.App package version, or <c>null</c> when it cannot be determined.</summary>
    /// <remarks>
    /// A version stated in a project file comes first, even on a reference whose condition is false. An app that gets
    /// Altinn.App through another package can tell Studio its version that way.
    /// </remarks>
    SemanticVersion? GetAppLibVersion();

    /// <summary>
    /// Gets the languages the app has text resources in.
    /// </summary>
    List<string> GetLanguages();

    /// <summary>
    /// Returns a specific text resource written in the old text format
    /// based on language code from the application.
    /// </summary>
    /// <remarks>
    /// Format of the dictionary is: &lt;textResourceElementId &lt;language, textResourceElement&gt;&gt;
    /// </remarks>
    Task<TextResource> GetText(string language, CancellationToken cancellationToken = default);

    /// <summary>
    /// Check if app uses layout sets or not based on whether
    /// the list of layout set names actually are layout set names
    /// or only the default folder for layouts
    /// </summary>
    /// <returns>A boolean representing if the app uses layout sets or not</returns>
    bool AppUsesLayoutSets();

    /// <summary>
    /// Gets a list of all layout set names
    /// <remarks>If app does not use layout set the default folder for layouts "layouts" will be returned</remarks>
    /// </summary>
    /// <returns>An array of all layout set names</returns>
    string[] GetLayoutSetNames();

    /// <summary>
    /// Gets layout-sets.json.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="Exceptions.AppDevelopment.NoLayoutSetsFileFoundException">The app has no layout sets.</exception>
    Task<LayoutSets> GetLayoutSetsFile(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the names of the folders under App/ui.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="LibGit2Sharp.NotFoundException">The app has no App/ui.</exception>
    Task<IEnumerable<string>> GetUiFolders(CancellationToken cancellationToken = default);

    /// <summary>
    /// Determines whether a layout set folder of exactly this name exists. Matching by exact name makes a
    /// case-insensitive file system behave like Linux.
    /// </summary>
    bool LayoutSetFolderExistsByExactName(string? layoutSetName);

    /// <summary>
    /// Gets all layout names for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <returns>An array with the name of all layout files under the specific layout set</returns>
    /// <exception cref="FileNotFoundException">
    /// Thrown if a layout set is named and no layout set folder of exactly that name exists
    /// </exception>
    string[] GetLayoutNames(string? layoutSetName);

    /// <summary>
    /// Determines whether the layout set holds a layout file of exactly this name. Matching by exact name
    /// makes a case-insensitive file system behave like Linux.
    /// </summary>
    bool LayoutFileExistsByExactName(string? layoutSetName, string layoutName);

    /// <summary>
    /// Returns the layout for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="layoutName">The name of layout file</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The layout</returns>
    Task<JsonNode> GetLayout(string? layoutSetName, string layoutName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns all the layouts for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A list of all layouts for a layout set</returns>
    Task<Dictionary<string, JsonNode>> GetFormLayouts(
        string? layoutSetName,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the Settings.json of a layout set.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <exception cref="FileNotFoundException">The layout set has no Settings.json.</exception>
    Task<LayoutSettings> GetLayoutSettings(string? layoutSetName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the Settings.json of a layout set, or settings with all its layouts in order when it has none.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<LayoutSettings> GetLayoutSettingsOrDefault(
        string? layoutSetName,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the same as <see cref="GetLayoutSettingsOrDefault"/>, with the properties Studio does not know too.
    /// </summary>
    /// <param name="layoutSetName">The layout set, or null in an app without layout sets.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<JsonNode> GetLayoutSettingsJsonOrDefault(string? layoutSetName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets App/ui/Settings.json, which holds what all layout sets share, or null when the app has none.
    /// </summary>
    /// <param name="cancellationToken">Stops the work.</param>
    Task<UiSettings?> GetGlobalSettingsFile(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the RuleHandler.js for a specific layout set
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The content of Settings.json</returns>
    Task<string> GetRuleHandler(string? layoutSetName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the RuleConfiguration.json for a specific layout set, with its content in the <c>data</c> property also
    /// when the file has it at the root.
    /// </summary>
    /// <param name="layoutSetName">The name of the layout set where the layout belong</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The content of RuleConfiguration.json</returns>
    Task<string> GetRuleConfiguration(string? layoutSetName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets a list of file names from the Options folder representing the available options lists.
    /// </summary>
    /// <returns>A list of option list names.</returns>
    string[] GetOptionsListIds();

    /// <summary>
    /// Gets a specific options list with the provided id.
    /// </summary>
    /// <param name="optionsListId">The name of the options list to fetch.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The options list as a string.</returns>
    Task<string> GetOptionsList(string optionsListId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the content of process.bpmn.
    /// </summary>
    Stream GetProcessDefinitionFile();

    /// <summary>
    /// Gets the process that process.bpmn defines.
    /// </summary>
    Definitions GetProcessDefinitions();

    /// <summary>
    /// Checks if image already exists in wwwroot
    /// </summary>
    /// <param name="imageFilePath">The file path of the image from wwwroot</param>
    /// <returns>A boolean indication if image exists</returns>
    bool DoesImageExist(string imageFilePath);

    /// <summary>
    /// Gets all image filePathNames from App/wwwroot folder of local repo
    /// </summary>
    /// <returns>Array of file paths to all images in App/wwwroot</returns>
    List<string> GetAllImageFileNames();
}
