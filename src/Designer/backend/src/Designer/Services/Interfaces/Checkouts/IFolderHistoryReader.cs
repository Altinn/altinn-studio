using System.Collections.Generic;
using System.Threading;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces.Checkouts;

/// <summary>
/// Reads who created and last changed the folders of a repository, from the history in a developer's checkout.
/// </summary>
public interface IFolderHistoryReader
{
    /// <summary>
    /// Reads the history of each top-level folder on the remote default branch, as of the last fetch.
    /// </summary>
    /// <returns>
    /// The history by folder name, which is empty when there is no checkout or it lacks the remote default branch.
    /// </returns>
    Dictionary<string, FolderHistory> ReadTopLevelFolders(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    );
}
