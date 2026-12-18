using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Exceptions.Options;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;

namespace Altinn.Studio.Designer.Services.Implementation;

/// <summary>
/// Finds the components that use the app's code lists, through <c>optionsId</c> or an <c>optionLabel</c>
/// expression.
/// </summary>
public class OptionListReferenceService(
    IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
    IAppDevelopmentService appDevelopmentService,
    IAppVersionService appVersionService,
    IUiFoldersService uiFoldersService
) : IOptionListReferenceService
{
    /// <inheritdoc />
    public async Task<List<OptionListReference>> GetAllOptionListReferences(
        AltinnRepoEditingContext editingContext,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        AltinnAppGitRepository repository = altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            editingContext.Org,
            editingContext.Repo,
            editingContext.Developer
        );
        HashSet<string> optionListIds = [.. repository.GetOptionsListIds()];
        if (optionListIds.Count == 0)
        {
            return [];
        }

        List<OptionListReference> references = [];
        foreach (LayoutFolder folder in await GetLayoutFolders(editingContext, repository, cancellationToken))
        {
            foreach (string layoutName in repository.GetLayoutNames(folder.LayoutSetId))
            {
                JsonNode layout = await repository.GetLayout(folder.LayoutSetId, layoutName, cancellationToken);
                AddReferences(references, optionListIds, folder, layoutName, layout);
            }
        }

        return references;
    }

    /// <inheritdoc />
    public async Task<bool> IsOptionListInUse(
        AltinnRepoEditingContext editingContext,
        string optionListId,
        CancellationToken cancellationToken = default
    )
    {
        List<OptionListReference> references = await GetAllOptionListReferences(editingContext, cancellationToken);
        return references.Exists(reference => reference.OptionListId == optionListId);
    }

    private async Task<IEnumerable<LayoutFolder>> GetLayoutFolders(
        AltinnRepoEditingContext editingContext,
        AltinnAppGitRepository repository,
        CancellationToken cancellationToken
    )
    {
        if (appVersionService.IsV9App(editingContext))
        {
            return await GetUiFolders(editingContext, repository, cancellationToken);
        }

        // An app whose version is unknown may be a v9 app, and the v8 search below would miss its UI folders.
        if (appVersionService.GetAppLibVersion(editingContext) is null)
        {
            throw new OptionListUsageUnknownException(
                "The app's Altinn.App version is unknown, so Designer cannot tell where its layouts are."
            );
        }

        // The v8 code is frozen, and Designer has never searched a v8 app without layout sets.
        return repository.AppUsesLayoutSets()
            ? await GetLayoutSetFolders(editingContext, repository, cancellationToken)
            : [];
    }

    /// <summary>
    /// A v9 app has no layout-sets.json. Its UI folders are named after their tasks, so a folder's name stands in
    /// for both the layout set and the task, as in the other editors. A subform, or a folder that no task uses,
    /// has no task. Every folder is searched, as every layout set folder is in a v8 app.
    /// </summary>
    private async Task<IEnumerable<LayoutFolder>> GetUiFolders(
        AltinnRepoEditingContext editingContext,
        AltinnAppGitRepository repository,
        CancellationToken cancellationToken
    )
    {
        IEnumerable<string> folderNames;
        try
        {
            folderNames = await repository.GetUiFolders(cancellationToken);
        }
        catch (LibGit2Sharp.NotFoundException)
        {
            return [];
        }

        Dictionary<string, UiFolderLayoutSetDto> layoutSets = (
            await uiFoldersService.GetLayoutSets(editingContext, cancellationToken)
        ).ToDictionary(layoutSet => layoutSet.Id, StringComparer.Ordinal);

        return folderNames.Select(folderName =>
        {
            UiFolderLayoutSetDto? layoutSet = layoutSets.GetValueOrDefault(folderName);
            bool belongsToTask = layoutSet is not null && layoutSet.Type != Constants.General.SubformId;
            return new LayoutFolder(folderName, belongsToTask ? folderName : null, layoutSet?.TaskType);
        });
    }

    private async Task<IEnumerable<LayoutFolder>> GetLayoutSetFolders(
        AltinnRepoEditingContext editingContext,
        AltinnAppGitRepository repository,
        CancellationToken cancellationToken
    )
    {
        LayoutSetsModel layoutSetsModel = await appDevelopmentService.GetLayoutSetsExtended(
            editingContext,
            cancellationToken
        );
        return repository
            .GetLayoutSetNames()
            .Select(layoutSetName =>
            {
                TaskModel? task = layoutSetsModel.Sets.Find(set => set.Id == layoutSetName)?.Task;
                return new LayoutFolder(layoutSetName, task?.Id, task?.Type);
            });
    }

    private static void AddReferences(
        List<OptionListReference> references,
        HashSet<string> optionListIds,
        LayoutFolder folder,
        string layoutName,
        JsonNode layout
    )
    {
        if (layout["data"] is not JsonObject page)
        {
            return;
        }

        // A page's own settings, such as its hidden expression, can name a code list too. The page is then listed
        // without a component.
        List<string> pageOptionListIds = [];
        foreach (KeyValuePair<string, JsonNode?> setting in page.Where(setting => setting.Key != "layout"))
        {
            AddOptionLabelIds(setting.Value, pageOptionListIds);
        }
        foreach (
            string optionListId in pageOptionListIds.Distinct(StringComparer.Ordinal).Where(optionListIds.Contains)
        )
        {
            GetOrAddSource(references, optionListId, folder, layoutName);
        }

        if (page["layout"] is not JsonArray components)
        {
            return;
        }

        foreach (JsonNode? component in components)
        {
            if (component is null)
            {
                continue;
            }

            string? componentId = component["id"]?.ToString();
            foreach (string optionListId in GetUsedOptionListIds(component).Where(optionListIds.Contains))
            {
                GetOrAddSource(references, optionListId, folder, layoutName).ComponentIds.Add(componentId);
            }
        }
    }

    /// <summary>
    /// Returns the ids of the code lists that a component names in <c>optionsId</c> or in an <c>optionLabel</c>
    /// expression anywhere in its settings. The app accepts only a literal id in <c>optionLabel</c>, so every such use
    /// is found.
    /// </summary>
    private static List<string> GetUsedOptionListIds(JsonNode component)
    {
        List<string> usedIds = [];
        if (TryGetString(component["optionsId"], out string? optionsId))
        {
            usedIds.Add(optionsId);
        }
        AddOptionLabelIds(component, usedIds);
        return [.. usedIds.Distinct(StringComparer.Ordinal)];
    }

    private static void AddOptionLabelIds(JsonNode? node, List<string> usedIds)
    {
        if (node is JsonObject jsonObject)
        {
            foreach (KeyValuePair<string, JsonNode?> property in jsonObject)
            {
                AddOptionLabelIds(property.Value, usedIds);
            }
        }
        else if (node is JsonArray jsonArray)
        {
            if (
                jsonArray.Count > 1
                && TryGetString(jsonArray[0], out string? functionName)
                && functionName == "optionLabel"
                && TryGetString(jsonArray[1], out string? optionListId)
            )
            {
                usedIds.Add(optionListId);
            }
            foreach (JsonNode? item in jsonArray)
            {
                AddOptionLabelIds(item, usedIds);
            }
        }
    }

    private static bool TryGetString(JsonNode? node, [NotNullWhen(true)] out string? value)
    {
        value = null;
        return node is JsonValue jsonValue && jsonValue.TryGetValue(out value) && !string.IsNullOrEmpty(value);
    }

    private static OptionListIdSource GetOrAddSource(
        List<OptionListReference> references,
        string optionListId,
        LayoutFolder folder,
        string layoutName
    )
    {
        OptionListReference? reference = references.Find(existing => existing.OptionListId == optionListId);
        if (reference is null)
        {
            reference = new OptionListReference { OptionListId = optionListId, OptionListIdSources = [] };
            references.Add(reference);
        }

        OptionListIdSource? source = reference.OptionListIdSources.Find(existing =>
            existing.LayoutSetId == folder.LayoutSetId && existing.LayoutName == layoutName
        );
        if (source is null)
        {
            source = new OptionListIdSource
            {
                LayoutSetId = folder.LayoutSetId,
                LayoutName = layoutName,
                ComponentIds = [],
                TaskId = folder.TaskId,
                TaskType = folder.TaskType,
            };
            reference.OptionListIdSources.Add(source);
        }

        return source;
    }

    private sealed record LayoutFolder(string LayoutSetId, string? TaskId, string? TaskType);
}
