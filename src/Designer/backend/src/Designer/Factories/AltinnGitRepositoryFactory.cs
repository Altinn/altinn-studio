using System;
using System.IO;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Designer.Configuration;
using Altinn.Studio.Designer.Helpers.Extensions;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Factories;

/// <summary>
/// Factory class for creating <see cref="AltinnGitRepository"/> objects.
/// </summary>
public class AltinnGitRepositoryFactory : IAltinnGitRepositoryFactory
{
    private readonly string _repositoriesRootDirectory;

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnGitRepositoryFactory"/> class.
    /// </summary>
    /// <param name="serviceRepositorySettings">Settings controlling where to find the repositories (using the value <see cref="ServiceRepositorySettings.RepositoryLocation"/>.</param>
    public AltinnGitRepositoryFactory(ServiceRepositorySettings serviceRepositorySettings)
        : this(serviceRepositorySettings.RepositoryLocation) { }

    /// <summary>
    /// Initializes a new instance of the <see cref="AltinnGitRepositoryFactory"/> class.
    /// </summary>
    /// <param name="repositoriesRootDirectory">Full path to the root directory where the repositories reside on-disk.</param>
    public AltinnGitRepositoryFactory(string repositoriesRootDirectory)
    {
        _repositoriesRootDirectory = Path.GetFullPath(repositoriesRootDirectory); // We do this to normalize the path according to the OS and avoid slashes in all directions.
    }

    /// <summary>
    /// Creates an instance of <see cref="AltinnGitRepository"/>
    /// </summary>
    /// <returns><see cref="AltinnGitRepository"/></returns>
    public AltinnGitRepository GetAltinnGitRepository(string org, string repository, string developer)
    {
        var repositoryDirectory = GetRepositoryPath(org, repository, developer);
        return new AltinnGitRepository(org, repository, developer, _repositoriesRootDirectory, repositoryDirectory);
    }

    /// <summary>
    /// Creates an instance of <see cref="AltinnAppGitRepository"/>
    /// </summary>
    /// <returns><see cref="AltinnAppGitRepository"/></returns>
    public AltinnAppGitRepository GetAltinnAppGitRepository(string org, string repository, string developer)
    {
        var repositoryDirectory = GetRepositoryPath(org, repository, developer);
        return new AltinnAppGitRepository(org, repository, developer, _repositoriesRootDirectory, repositoryDirectory);
    }

    /// <summary>
    /// Gets the full path to a repository.
    /// </summary>
    /// <param name="org">Organization owning the repository identified by it's short name.</param>
    /// <param name="repository">Repository name to search for schema files.</param>
    /// <param name="developer">Developer that is working on the repository.</param>
    /// <returns>Returns the full, OS normalized, path to the root directory of the repository.</returns>
    public string GetRepositoryPath(string org, string repository, string developer)
    {
        string[] paths =
        {
            _repositoriesRootDirectory,
            developer.AsFileName(),
            org.AsFileName(),
            repository.AsFileName(),
        };
        return Path.Combine(paths);
    }

    /// <summary>
    /// Creates an instance of <see cref="AltinnOrgGitRepository"/>
    /// </summary>
    /// <returns><see cref="AltinnOrgGitRepository"/></returns>
    public AltinnOrgGitRepository GetAltinnOrgGitRepository(string org, string repository, string developer)
    {
        var repositoryDirectory = GetRepositoryPath(org, repository, developer);
        return new AltinnOrgGitRepository(org, repository, developer, _repositoriesRootDirectory, repositoryDirectory);
    }

    /// <summary>
    /// Opens the files of a checkout, as the type for what the repository holds. Only code that holds the checkout's
    /// lock may write to them, so this is not on <see cref="IAltinnGitRepositoryFactory"/>.
    /// </summary>
    internal AltinnGitRepository Open(AltinnRepoEditingContext repo)
    {
        string directory = GetRepositoryPath(repo.Org, repo.Repo, repo.Developer);
        return RepositoryIdentifier.KindOf(repo.Org, repo.Repo) switch
        {
            RepositoryKind.App => GetAltinnAppGitRepository(repo.Org, repo.Repo, repo.Developer),
            RepositoryKind.Content => GetAltinnOrgGitRepository(repo.Org, repo.Repo, repo.Developer),
            RepositoryKind.DataModels => new DataModelGitRepository(
                repo.Org,
                repo.Repo,
                repo.Developer,
                _repositoriesRootDirectory,
                directory
            ),
            RepositoryKind.Resources => new ResourceGitRepository(
                repo.Org,
                repo.Repo,
                repo.Developer,
                _repositoriesRootDirectory,
                directory
            ),
            RepositoryKind kind => throw new ArgumentOutOfRangeException(nameof(repo), kind, null),
        };
    }

    IRepoFilesReader IAltinnGitRepositoryFactory.GetAltinnGitRepository(
        string org,
        string repository,
        string developer
    ) => GetAltinnGitRepository(org, repository, developer);

    IAppFilesReader IAltinnGitRepositoryFactory.GetAltinnAppGitRepository(
        string org,
        string repository,
        string developer
    ) => GetAltinnAppGitRepository(org, repository, developer);

    IContentFilesReader IAltinnGitRepositoryFactory.GetAltinnOrgGitRepository(
        string org,
        string repository,
        string developer
    ) => GetAltinnOrgGitRepository(org, repository, developer);
}
