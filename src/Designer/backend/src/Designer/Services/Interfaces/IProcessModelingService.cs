#nullable disable
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Models;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IProcessModelingService
{
    /// <summary>
    /// Saves the process definition file for a given app.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="bpmnStream">A <see cref="Stream"/> that should be saved to process definition file.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task SaveProcessDefinitionAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        Stream bpmnStream,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Renames a task id in the process definition, updating the task element and every reference to it.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="oldId">The current task id.</param>
    /// <param name="newId">The new task id.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task UpdateTaskId(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string oldId,
        string newId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Points every subform PDF task that names a UI folder in <c>subformUiFolder</c> to the folder's new name, or
    /// removes the reference when the folder is deleted, so the task asks for a folder instead of naming a missing one.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="uiFolder">The UI folder that was renamed or deleted.</param>
    /// <param name="newUiFolder">The folder's new name, or null when it was deleted.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>Whether the process definition changed.</returns>
    Task<bool> UpdateSubformUiFolder(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string uiFolder,
        string newUiFolder,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the process definition file stream for a given app.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <returns>A <see cref="Stream"/> of a process definition file.</returns>
    Stream GetProcessDefinitionStream(AltinnRepoEditingContext altinnRepoEditingContext);

    /// <summary>
    /// Adds a simple dataType to applicationMetadata.
    /// Used for adding a dataType when signing and payment tasks are added to the process.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="dataTypeId">Id for the added data type</param>
    /// <param name="taskId">Id for the task that the data type is connected to</param>
    /// <param name="allowedContributors">Allowed allowed contributors</param>
    /// <param name="allowedContentTypes">Content types the data type accepts; defaults to <c>application/json</c> when not given.</param>
    /// <param name="minCount">The number of data elements the task requires; defaults to 0 when not given.</param>
    /// <param name="maxCount">The most data elements the task allows, 0 for no limit; defaults to 1 when not given.</param>
    /// <param name="actionRequiredToRead">The policy action a caller needs to read the data elements in Storage.</param>
    /// <param name="actionRequiredToWrite">The policy action a caller needs to write the data elements in Storage.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task AddDataTypeToApplicationMetadataAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string dataTypeId,
        string taskId,
        List<string> allowedContributors,
        List<string> allowedContentTypes = null,
        int? minCount = null,
        int? maxCount = null,
        string actionRequiredToRead = null,
        string actionRequiredToWrite = null,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Deletes a simple dataType from applicationMetadata.
    /// Used for deleting a dataType when signing and payment tasks are removed from the process.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="dataTypeId">Id for the data type to remove</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    Task DeleteDataTypeFromApplicationMetadataAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string dataTypeId,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Requires an action to read and write a data type that is in applicationMetadata.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="dataTypeId">Id for the data type</param>
    /// <param name="action">The action to require</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>Whether the data type was found.</returns>
    Task<bool> RequireActionOnDataTypeAsync(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string dataTypeId,
        string action,
        CancellationToken cancellationToken = default
    );

    /// <summary>
    /// Gets the task type from a process definition.
    /// </summary>
    /// <param name="altinnRepoEditingContext">An <see cref="AltinnRepoEditingContext"/>.</param>
    /// <param name="layoutSetId">The id of the layoutSet to check</param>
    /// <returns>The task type</returns>
    public Task<string> GetTaskTypeFromProcessDefinition(
        AltinnRepoEditingContext altinnRepoEditingContext,
        string layoutSetId
    );
}
