using System;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces.Organisation;

/// <summary>
/// Publishes changes to an organization's library, on the default branch of its content repository.
/// </summary>
public interface IOrgLibraryPublisher
{
    /// <summary>
    /// Writes files in the developer's checkout and publishes them on top of what others have published.
    /// </summary>
    /// <param name="repo">The content repository.</param>
    /// <param name="baseCommitSha">
    /// The commit the developer saw when making the changes. The files are written as of it, so that changes others
    /// have published since are merged and not overwritten.
    /// </param>
    /// <param name="message">The commit message.</param>
    /// <param name="writeFiles">Writes the changed files in the checkout.</param>
    /// <param name="cancellationToken">Stops the wait for the checkout, and the writing.</param>
    /// <exception cref="LibGit2Sharp.NonFastForwardException">
    /// Others have changed the same lines. The changes are then in a branch of their own in Gitea. It is also thrown
    /// when the checkout has changes that prevent it from being brought up to date, and then nothing is published.
    /// </exception>
    Task Publish(
        AltinnAuthenticatedRepoEditingContext repo,
        string? baseCommitSha,
        string message,
        Func<IRepoFiles, CancellationToken, Task> writeFiles,
        CancellationToken cancellationToken = default
    );
}
