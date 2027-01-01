using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces.GitOps;

/// <summary>
/// The git operations on Studio's own clones of the GitOps repositories, on their default branch. Deployments to an
/// organization run one at a time, which keeps others away from its clone.
/// </summary>
public interface IGitOpsClone
{
    /// <summary>
    /// Clones the repository into a folder that does not exist yet.
    /// </summary>
    void Clone(AltinnAuthenticatedRepoEditingContext repo, string path);

    /// <summary>
    /// Makes an existing clone what a new one would be, with no local commits or files.
    /// </summary>
    void ResetToRemote(AltinnAuthenticatedRepoEditingContext repo, string path);

    /// <summary>
    /// Commits every change and pushes it.
    /// </summary>
    void CommitAndPush(AltinnAuthenticatedRepoEditingContext repo, string path, string message);
}
