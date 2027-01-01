using System.Collections.Generic;

namespace Altinn.Studio.Designer.Models.Checkouts;

/// <summary>
/// What came of switching a checkout to another branch.
/// </summary>
public abstract record SwitchResult
{
    private SwitchResult() { }

    /// <summary>
    /// The branch is checked out.
    /// </summary>
    /// <param name="Status">The status after switching.</param>
    public sealed record Switched(RepoStatus Status) : SwitchResult;

    /// <summary>
    /// Nothing changed, because the checkout has changes that are not shared.
    /// </summary>
    /// <param name="CurrentBranch">The branch that is still checked out.</param>
    /// <param name="Files">The changed files.</param>
    public sealed record UncommittedChanges(string CurrentBranch, IReadOnlyList<RepositoryContent> Files)
        : SwitchResult;
}
