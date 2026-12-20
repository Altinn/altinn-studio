using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;

namespace Altinn.Studio.Designer.Services.Interfaces;

/// <summary>
/// The status of an app as a build reads it: from applicationmetadata.json on the branch that is built.
/// </summary>
public interface IAppStatusService
{
    /// <summary>
    /// Returns the status committed on the remote branch that is checked out in the developer's clone, or null when
    /// there is none Designer can use.
    /// </summary>
    Task<AppStatus?> GetCommittedAppStatus(AltinnRepoEditingContext editingContext);

    /// <summary>
    /// Sets the status in the developer's clone, and commits and pushes applicationmetadata.json alone.
    /// </summary>
    /// <exception cref="Exceptions.SourceControl.OtherAppMetadataChangesException">
    /// The file has other uncommitted changes, and <paramref name="otherChanges"/> does not say what to do with them.
    /// </exception>
    Task SetAppStatus(
        AltinnAuthenticatedRepoEditingContext authenticatedContext,
        AppStatus status,
        OtherAppMetadataChanges? otherChanges,
        CancellationToken cancellationToken = default
    );
}
