#nullable disable
using Altinn.Studio.Designer.Infrastructure.GitRepository;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>
/// Opens the files of a checkout to read them. To write, use <see cref="Checkouts.IRepoCheckout.Edit{TFiles}"/>, which
/// holds the lock on the checkout meanwhile.
/// </summary>
public interface IAltinnGitRepositoryFactory
{
    /// <summary>
    /// Opens the files of a checkout of any repository.
    /// </summary>
    /// <param name="org">The organization owning the repository identified by its short name as defined in Gitea.</param>
    /// <param name="repository">The name of the repository as specified in Gitea.</param>
    /// <param name="developer">The user name of the developer working on the repository.</param>
    IRepoFilesReader GetAltinnGitRepository(string org, string repository, string developer);

    /// <summary>
    /// Opens the files of an app's checkout.
    /// </summary>
    /// <param name="org">The organization owning the repository identified by its short name as defined in Gitea.</param>
    /// <param name="repository">The name of the repository as specified in Gitea.</param>
    /// <param name="developer">The user name of the developer working on the repository.</param>
    IAppFilesReader GetAltinnAppGitRepository(string org, string repository, string developer);

    /// <summary>
    /// Opens the files of a checkout of the repository an organization shares code lists and texts in.
    /// </summary>
    /// <param name="org">The organization owning the repository identified by its short name as defined in Gitea.</param>
    /// <param name="repository">The name of the repository as specified in Gitea.</param>
    /// <param name="developer">The user name of the developer working on the repository.</param>
    IContentFilesReader GetAltinnOrgGitRepository(string org, string repository, string developer);

    /// <summary>
    /// Gets the full path to a repository.
    /// </summary>
    /// <param name="org">The organization owning the repository, identified by its short name.</param>
    /// <param name="repository">The name of the repository</param>
    /// <param name="developer">The developer's user name associated with the repository.</param>
    /// <returns>The full, OS-normalized path to the root directory of the repository.</returns>
    string GetRepositoryPath(string org, string repository, string developer);
}
