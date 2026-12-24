using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;

namespace Altinn.Studio.Designer.Services.Interfaces;

public interface IUiFoldersService
{
    public Task<IEnumerable<UiFolderLayoutSetDto>> GetLayoutSets(
        AltinnRepoEditingContext context,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<UiFolderLayoutSetDto>> AddLayoutSet(
        IAppFiles files,
        LayoutSetConfig newLayoutSet,
        TaskType? taskType,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<UiFolderLayoutSetDto>> UpdateLayoutSetName(
        IAppFiles files,
        string oldLayoutSetName,
        string newLayoutSetName,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Validates that a process task can be renamed. A task whose layout set folder carries its id can only
    /// take a new id that the layout set could also be renamed to.
    /// </summary>
    public Task ValidateTaskIdChange(
        AltinnRepoEditingContext editingContext,
        string oldTaskId,
        string newTaskId,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<UiFolderLayoutSetDto>> DeleteLayoutSet(
        IAppFiles files,
        string layoutSetToDeleteId,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<UiFolderLayoutSetDto>> GetLayoutSetsExtended(
        AltinnRepoEditingContext context,
        CancellationToken cancellationToken
    );

    public Task<ValidationOnNavigation?> GetGlobalValidationOnNavigation(
        AltinnRepoEditingContext context,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<ValidationOnNavigationDto>> GetLayoutSetsValidationOnNavigation(
        AltinnRepoEditingContext editingContext,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<PageValidationOnNavigationDto>> GetPagesValidationOnNavigation(
        AltinnRepoEditingContext editingContext,
        CancellationToken cancellationToken
    );

    public Task SaveGlobalValidationOnNavigation(
        IAppFiles files,
        ValidationOnNavigation? config,
        CancellationToken cancellationToken
    );

    public Task SaveLayoutSetsValidationOnNavigation(
        IAppFiles files,
        IEnumerable<ValidationOnNavigationDto> settings,
        CancellationToken cancellationToken
    );

    public Task SavePagesValidationOnNavigation(
        IAppFiles files,
        IEnumerable<PageValidationOnNavigationDto> settings,
        CancellationToken cancellationToken
    );

    public Task<IEnumerable<TaskNavigationGroupDto>> GetGlobalTaskNavigationDto(
        AltinnRepoEditingContext editingContext,
        CancellationToken cancellationToken
    );

    public Task UpdateGlobalTaskNavigation(
        IAppFiles files,
        IEnumerable<TaskNavigationGroupDto> taskNavigationGroupDtoList,
        CancellationToken cancellationToken
    );

    /// <summary>
    /// Update layout references
    /// </summary>
    /// <param name="files">The files to change.</param>
    /// <param name="referencesToUpdate">The references to update.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    public Task<bool> UpdateLayoutReferences(
        IAppFiles files,
        List<Reference> referencesToUpdate,
        CancellationToken cancellationToken
    );
}
