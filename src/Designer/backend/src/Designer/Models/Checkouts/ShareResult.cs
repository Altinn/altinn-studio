using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Designer.Models.Checkouts;

/// <summary>
/// What came of sharing the changes in a checkout.
/// </summary>
public abstract record ShareResult
{
    private ShareResult() { }

    /// <summary>
    /// The changes are in Gitea.
    /// </summary>
    /// <param name="IncomingFiles">The files that changed in the checkout because someone else had pushed first.</param>
    public sealed record Shared(ValueList<string> IncomingFiles) : ShareResult;

    /// <summary>
    /// There were no changes, and Gitea already has every commit.
    /// </summary>
    public sealed record NothingToShare : ShareResult;

    /// <summary>
    /// Someone else has changed the same lines. The changes are committed in the checkout, and the files have conflict
    /// markers for the user to handle.
    /// </summary>
    /// <param name="Files">The files with conflicts.</param>
    public sealed record Conflict(ValueList<string> Files) : ShareResult;

    /// <summary>
    /// Gitea refused the push, such as to a protected branch. The changes are committed in the checkout, and the next
    /// share pushes them.
    /// </summary>
    /// <param name="Reason">What Gitea answered.</param>
    public sealed record Rejected(string Reason) : ShareResult;
}
