#nullable disable
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Infrastructure.GitRepository;

/// <summary>
/// Class representing a Altinn Git Repository, either an app or a datamodels repository,
/// ie. the shared properties and functionality between the different types of repositories.
/// </summary>
/// <remarks>This class knows that the repository is an Altinn Repository and hence knows
/// about folders and file names and can map them to their respective models.
/// It should however only have methods that are shared between the different types of Altinn Repositories
/// and not any methods that are specific to App or Datamodels repositories.</remarks>
public class AltinnGitRepository : GitRepository, IRepoFiles
{
    private const string STUDIO_SETTINGS_FILEPATH = ".altinnstudio/settings.json";

    private static readonly JsonSerializerOptions s_settingsJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private AltinnStudioSettings _altinnStudioSettings;

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnGitRepository"/> class.
    /// </summary>
    /// <param name="org">Organization owning the repository identified by it's short name.</param>
    /// <param name="repository">Repository name to search for schema files.</param>
    /// <param name="developer">Developer that is working on the repository.</param>
    /// <param name="repositoriesRootDirectory">Base path (full) for where the repository resides on-disk.</param>
    /// <param name="repositoryDirectory">Full path to the root directory of this repository on-disk.</param>
    public AltinnGitRepository(
        string org,
        string repository,
        string developer,
        string repositoriesRootDirectory,
        string repositoryDirectory
    )
        : base(repositoriesRootDirectory, repositoryDirectory)
    {
        Guard.AssertNotNullOrEmpty(org, nameof(org));
        Guard.AssertNotNullOrEmpty(repository, nameof(repository));
        Guard.AssertNotNullOrEmpty(developer, nameof(developer));

        Org = org;
        Repository = repository;
        Developer = developer;
    }

    /// <summary>
    /// Short name representing the organization that owns the repository as defined in Gitea.
    /// </summary>
    public string Org { get; private set; }

    /// <summary>
    /// Name of the repository as defined in Gitea.
    /// </summary>
    public string Repository { get; private set; }

    /// <summary>
    /// Short name of the developer, as defined in Gitea, that is working on the repository.
    /// </summary>
    public string Developer { get; private set; }

    /// <inheritdoc/>
    public AltinnRepoEditingContext EditingContext =>
        AltinnRepoEditingContext.FromOrgRepoDeveloper(Org, Repository, Developer);

    /// <inheritdoc/>
    public RepositoryKind Kind => RepositoryIdentifier.KindOf(Org, Repository);

    // What the settings file calls the kind. It has names for two of them, and nothing here reads it.
    private AltinnRepositoryType SettingsRepoType =>
        Kind == RepositoryKind.DataModels ? AltinnRepositoryType.Datamodels : AltinnRepositoryType.App;

    /// <inheritdoc/>
    public async Task SaveAltinnStudioSettings(AltinnStudioSettings altinnStudioSettings)
    {
        await WriteObjectByRelativePath(STUDIO_SETTINGS_FILEPATH, altinnStudioSettings, true);
    }

    /// <inheritdoc/>
    public AltinnCoreFile GetAltinnCoreFileByRelativePath(string relativeFilepath)
    {
        string absoluteFilepath = GetAbsoluteFileOrDirectoryPathSanitized(relativeFilepath);
        return AltinnCoreFile.CreateFromPath(absoluteFilepath, RepositoryDirectory);
    }

    /// <inheritdoc/>
    public async Task<AltinnStudioSettings> GetAltinnStudioSettings()
    {
        if (_altinnStudioSettings != null)
        {
            return _altinnStudioSettings;
        }

        // The settings file is missing, or lacks properties, in repositories from earlier versions of the app template.
        // The defaults reach the file the next time the settings are saved.
        AltinnStudioSettings settings = FileExistsByRelativePath(STUDIO_SETTINGS_FILEPATH)
            ? JsonSerializer.Deserialize<AltinnStudioSettings>(
                await ReadTextByRelativePath(STUDIO_SETTINGS_FILEPATH),
                s_settingsJsonOptions
            )
            : new AltinnStudioSettings { UseNullableReferenceTypes = false };
        if (settings.RepoType == AltinnRepositoryType.Unknown)
        {
            settings.RepoType = SettingsRepoType;
        }

        _altinnStudioSettings = settings;
        return settings;
    }
}
