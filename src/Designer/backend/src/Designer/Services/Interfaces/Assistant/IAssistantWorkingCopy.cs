using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Assistant;

namespace Altinn.Studio.Designer.Services.Interfaces.Assistant;

/// <summary>
/// The developer's working copy as the assistant sees it: the files it starts from, and the changes it gives back.
/// </summary>
public interface IAssistantWorkingCopy
{
    /// <summary>
    /// Reads the files of the working copy, with the changes that are not committed.
    /// </summary>
    /// <returns>The files, or null if they are too large to send to the assistant.</returns>
    AssistantWorkingCopyFiles? ReadFiles(AltinnRepoEditingContext editingContext);

    /// <summary>
    /// Writes the change set of an answer into the working copy, if each file still has the content that the
    /// assistant started from and the working copy is still on <paramref name="branch"/>. Otherwise it writes nothing.
    /// </summary>
    Task<AssistantChangeSetOutcome> ApplyAsync(
        AltinnRepoEditingContext editingContext,
        string? branch,
        IReadOnlyList<AssistantFileChange> changes,
        CancellationToken cancellationToken = default
    );
}
