using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Designer.Models;

/// <summary>
/// Class representing context of an Altinn repository.
/// This class in part of internal domain model and should not be exposed to the outside world.
/// </summary>
public record AltinnRepoContext : AltinnOrgContext
{
    /// <summary>
    /// The name of the repository as specified in Gitea.
    /// </summary>
    public string Repo { get; }

    /// <summary>
    /// The owner and the name of the repository, which decide what it holds.
    /// </summary>
    public RepositoryIdentifier Repository { get; }

    protected AltinnRepoContext(string org, string repo)
        : base(org)
    {
        Repository = RepositoryIdentifier.Parse(org, repo);
        Repo = repo;
    }

    public static AltinnRepoContext FromOrgRepo(string org, string repo)
    {
        return new AltinnRepoContext(org, repo);
    }
}
