using System;
using System.Diagnostics.CodeAnalysis;
using Altinn.Studio.Designer.Helpers;

namespace Altinn.Studio.Designer.Models;

/// <summary>
/// A context class representing an Altinn repository in editing mode.
/// This class in part of internal domain model and should not be exposed to the outside world.
/// </summary>
public record AltinnRepoEditingContext : AltinnRepoContext
{
    /// <summary>
    /// Developer that is editing the repository.
    /// </summary>
    public string Developer { get; }

    protected AltinnRepoEditingContext(string org, string repo, string developer)
        : base(org, repo)
    {
        ValidateDeveloper(developer);
        Developer = developer;
    }

    private static void ValidateDeveloper(string developer)
    {
        Guard.AssertNotNullOrEmpty(developer, nameof(developer));
        if (!IsValidDeveloper(developer))
        {
            throw new ArgumentException("Provided developer name is not valid");
        }
    }

    private static bool IsValidDeveloper(string developer) =>
        !string.IsNullOrEmpty(developer) && AltinnRegexes.AltinnDeveloperNameRegex().IsMatch(developer);

    public static AltinnRepoEditingContext FromOrgRepoDeveloper(string org, string repo, string developer)
    {
        return new AltinnRepoEditingContext(org, repo, developer);
    }

    /// <summary>
    /// Creates the context when the organization, repository and developer names are valid, and returns false
    /// instead of throwing when one is not, as for names read from the file system.
    /// </summary>
    public static bool TryFromOrgRepoDeveloper(
        string org,
        string repo,
        string developer,
        [NotNullWhen(true)] out AltinnRepoEditingContext? context
    )
    {
        if (!Guard.IsValidOrganization(org) || !Guard.IsValidAppRepoName(repo) || !IsValidDeveloper(developer))
        {
            context = null;
            return false;
        }

        context = new AltinnRepoEditingContext(org, repo, developer);
        return true;
    }

    public string Path => System.IO.Path.Join(Developer, Org, Repo);
}
