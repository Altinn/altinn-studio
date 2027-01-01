#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using MediatR;

namespace Altinn.Studio.Designer.Services.Implementation;

public class LayoutService(
    IAltinnGitRepositoryFactory altinnGitRepositoryFactory,
    IPublisher mediatr,
    IAppDevelopmentService appDevelopmentService,
    IAppVersionService appVersionService
) : ILayoutService
{
    public async Task<LayoutSettings> GetLayoutSettings(
        AltinnRepoEditingContext editingContext,
        string layoutSetId,
        CancellationToken cancellationToken = default
    )
    {
        IAppFilesReader appRepository = altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            editingContext.Org,
            editingContext.Repo,
            editingContext.Developer
        );
        return await appRepository.GetLayoutSettingsOrDefault(layoutSetId, cancellationToken);
    }

    public async Task CreatePage(IAppFiles files, string layoutSetId, string pageId)
    {
        // Validated before the existing page is rewritten, so a refused name leaves the set untouched.
        files.EnsureLayoutWriteIsAllowed(layoutSetId, pageId);
        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        bool includeShowBackButton = !appVersionService.IsV9App(files.EditingContext);
        if (layoutSettings.Pages is not PagesWithOrder pages)
        {
            throw new InvalidOperationException("Cannot add order page to layout using groups.");
        }

        AltinnPageLayout pageLayout = new(files.LayoutSchemaUrl);
        if (pages.Order.Count > 0)
        {
            pageLayout = pageLayout.WithNavigationButtons(includeShowBackButton);
        }
        if (pages.Order.Count == 1)
        {
            string layoutName = pages.Order.First();
            JsonNode jsonNode = await files.GetLayout(layoutSetId, layoutName);
            AltinnPageLayout existingPage = new(jsonNode.AsObject());
            if (!existingPage.HasComponentOfType("NavigationButtons"))
            {
                existingPage.WithNavigationButtons(includeShowBackButton);
                await files.SaveLayout(layoutSetId, layoutName, existingPage.Structure);
            }
        }
        await files.CreatePageLayoutFile(layoutSetId, pageId, pageLayout);

        pages.Order.Add(pageId);
        await files.SaveLayoutSettings(layoutSetId, layoutSettings);

        LayoutSetConfig layoutSetConfig = await appDevelopmentService.GetLayoutSetConfig(
            files.EditingContext,
            layoutSetId
        );
        await mediatr.Publish(
            new LayoutPageAddedEvent
            {
                Files = files,
                LayoutName = pageId,
                LayoutSetConfig = layoutSetConfig,
            }
        );
    }

    public async Task DeletePage(IAppFiles files, string layoutSetId, string pageId)
    {
        // Published while the layout file is still there, since the cleanup of references reads it to find the
        // components on the page.
        await mediatr.Publish(
            new LayoutPageDeletedEvent
            {
                Files = files,
                LayoutName = pageId,
                LayoutSetName = layoutSetId,
            }
        );

        // Settings.json can name a page without a layout file when the repository was edited outside Designer.
        // Removing the page from the settings is all there is left to do.
        if (files.LayoutFileExistsByExactName(layoutSetId, pageId))
        {
            files.DeleteLayout(layoutSetId, pageId);
        }

        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        bool isPdfPage = false;
        if (layoutSettings.Pages is { } pages && pages.PdfLayoutName == pageId)
        {
            // The PDF page is usually in neither the order nor a group, but an app can list it in either too.
            pages.PdfLayoutName = null;
            isPdfPage = true;
        }

        string lastPageName = null;
        if (layoutSettings.Pages is PagesWithOrder pagesWithOrder)
        {
            if (pagesWithOrder.Order.Remove(pageId) && pagesWithOrder.Order.Count == 1)
            {
                lastPageName = pagesWithOrder.Order[0];
            }
        }
        else if (!isPdfPage)
        {
            throw new InvalidOperationException("Cannot delete order page from layout using groups.");
        }
        else if (layoutSettings.Pages is PagesWithGroups { Groups: { } groups })
        {
            groups.ForEach(group => group.Order.Remove(pageId));
            groups.RemoveAll(group => group.Order.Count == 0);
        }
        await files.SaveLayoutSettings(layoutSetId, layoutSettings);

        if (lastPageName is not null)
        {
            JsonNode lastLayout = await files.GetLayout(layoutSetId, lastPageName);
            AltinnPageLayout lastPage = new(lastLayout.AsObject());
            lastPage.RemoveAllComponentsOfType("NavigationButtons");
            await files.SaveLayout(layoutSetId, lastPageName, lastPage.Structure);
        }
    }

    public async Task RenamePage(IAppFiles files, string layoutSetId, string pageId, string newName)
    {
        files.UpdateFormLayoutName(layoutSetId, pageId, newName);

        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        switch (layoutSettings.Pages)
        {
            case PagesWithGroups pageWithGroups:
                Group group =
                    pageWithGroups.Groups?.FirstOrDefault(g => g?.Order?.Contains(pageId) == true)
                    ?? throw new InvalidOperationException($"Page '{pageId}' not found in group order.");
                ReplaceInOrder(group.Order, pageId, newName);
                break;

            case PagesWithOrder pagesWithOrder:
                ReplaceInOrder(pagesWithOrder.Order, pageId, newName);
                break;

            default:
                throw new InvalidOperationException("Unsupported layout settings type.");
        }

        await files.SaveLayoutSettings(layoutSetId, layoutSettings);

        await mediatr.Publish(
            new LayoutPageIdChangedEvent
            {
                Files = files,
                LayoutName = pageId,
                NewLayoutName = newName,
                LayoutSetName = layoutSetId,
            }
        );
    }

    private static void ReplaceInOrder(List<string> order, string oldName, string newName)
    {
        int index = order.IndexOf(oldName);
        if (index == -1)
        {
            throw new InvalidOperationException($"Page '{oldName}' not found in order.");
        }
        order[index] = newName;
    }

    public async Task UpdatePageOrder(IAppFiles files, string layoutSetId, Pages pages)
    {
        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        if (layoutSettings.Pages is not PagesWithOrder pagesWithOrder2)
        {
            throw new InvalidOperationException("Cannot update order in layout using groups.");
        }
        if (pages is not PagesWithOrder pagesWithOrder)
        {
            throw new InvalidOperationException("Cannot update order in layout using groups.");
        }
        pagesWithOrder2.Order = pagesWithOrder.Order;
        await files.SaveLayoutSettings(layoutSetId, layoutSettings);
    }

    public async Task<bool> IsLayoutUsingPageGroups(AltinnRepoEditingContext editingContext, string layoutSetId)
    {
        IAppFilesReader appRepository = altinnGitRepositoryFactory.GetAltinnAppGitRepository(
            editingContext.Org,
            editingContext.Repo,
            editingContext.Developer
        );
        LayoutSettings layoutSettings = await appRepository.GetLayoutSettingsOrDefault(layoutSetId);
        return layoutSettings.Pages is PagesWithGroups;
    }

    public async Task UpdatePageGroups(IAppFiles files, string layoutSetId, PagesWithGroups pagesWithGroups)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentException.ThrowIfNullOrEmpty(layoutSetId);
        ArgumentNullException.ThrowIfNull(pagesWithGroups);

        LayoutSettings originalLayoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        if (originalLayoutSettings.Pages is not PagesWithGroups originalPagesWithGroups)
        {
            throw new InvalidOperationException("Cannot update page groups in layout using order.");
        }
        IEnumerable<string> order = pagesWithGroups.Groups.SelectMany((group) => group.Order);
        IEnumerable<string> originalOrder = originalPagesWithGroups.Groups.SelectMany((group) => group.Order);
        var deletedPages = originalOrder.Except(order).ToList();
        var createdPages = order.Except(originalOrder).ToList();
        // Validated before the first delete, so a refused name leaves the set untouched.
        files.EnsureLayoutWritesAreAllowed(layoutSetId, createdPages, deletedPages);
        foreach (string pageId in deletedPages)
        {
            // Settings.json can list a page without a layout file when the repository was edited outside
            // Designer. Removing that page from the groups is all there is left to do.
            if (files.LayoutFileExistsByExactName(layoutSetId, pageId))
            {
                files.DeleteLayout(layoutSetId, pageId);
            }
            await mediatr.Publish(
                new LayoutPageDeletedEvent
                {
                    Files = files,
                    LayoutName = pageId,
                    LayoutSetName = layoutSetId,
                }
            );
        }
        LayoutSetConfig layoutSetConfig = await appDevelopmentService.GetLayoutSetConfig(
            files.EditingContext,
            layoutSetId
        );
        bool includeShowBackButton = !appVersionService.IsV9App(files.EditingContext);
        foreach (string pageId in createdPages)
        {
            // A layout file can already exist for a page Settings.json does not list, for instance one whose
            // name in Settings.json differs only in case. Adding the page keeps the content of that file.
            if (files.LayoutFileExistsByExactName(layoutSetId, pageId))
            {
                continue;
            }
            AltinnPageLayout altinnPageLayout = new(files.LayoutSchemaUrl);
            if (originalOrder.Any())
            {
                altinnPageLayout = altinnPageLayout.WithNavigationButtons(includeShowBackButton);
            }
            await files.CreatePageLayoutFile(layoutSetId, pageId, altinnPageLayout);
            await mediatr.Publish(
                new LayoutPageAddedEvent
                {
                    Files = files,
                    LayoutName = pageId,
                    LayoutSetConfig = layoutSetConfig,
                }
            );
        }
        originalLayoutSettings.Pages = pagesWithGroups;
        await files.SaveLayoutSettings(layoutSetId, originalLayoutSettings);
    }

    /// <exception cref="InvalidOperationException">
    /// Thrown when layout already uses page groups
    /// </exception>
    public async Task ConvertPagesToPageGroups(IAppFiles files, string layoutSetId)
    {
        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);
        if (layoutSettings.Pages is not PagesWithOrder pages)
        {
            throw new InvalidOperationException("Cannot convert layout to use page groups. Layout does not use order.");
        }
        List<string> pageOrder = pages.Order;
        var pagesWithGroups = layoutSettings.Pages.ToPagesWithGroups();
        Group group = new() { Order = pageOrder, Name = pageOrder.Count > 1 ? "Gruppe 1" : null };
        pagesWithGroups.Groups = [group];
        layoutSettings.Pages = pagesWithGroups;
        await files.SaveLayoutSettings(layoutSetId, layoutSettings);
    }

    /// <exception cref="InvalidOperationException">
    /// Thrown when layout does not use page groups
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown if a group is in an invalid configuration
    /// </exception>
    public async Task ConvertPageGroupsToPages(IAppFiles files, string layoutSetId)
    {
        LayoutSettings layoutSettings = await files.GetLayoutSettingsOrDefault(layoutSetId);

        if (layoutSettings.Pages is not PagesWithGroups pages)
        {
            throw new InvalidOperationException(
                "Cannot convert layout to use page groups. Layout does not use page groups."
            );
        }
        List<Group> pageGroups = pages.Groups;
        var pagesWithOrder = layoutSettings.Pages.ToPagesWithOrder();
        pagesWithOrder.Order = [];
        foreach (Group group in pageGroups)
        {
            foreach (string page in group.Order)
            {
                pagesWithOrder.Order.Add(page);
            }
        }
        layoutSettings.Pages = pagesWithOrder;
        await files.SaveLayoutSettings(layoutSetId, layoutSettings);
    }
}
