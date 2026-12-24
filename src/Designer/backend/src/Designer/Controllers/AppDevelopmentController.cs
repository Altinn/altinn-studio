using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.DataModeling.Metamodel;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Mappers;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NuGet.Versioning;
using IRepository = Altinn.Studio.Designer.Services.Interfaces.IRepository;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// Controller containing actions that concerns app-development
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/app-development")]
public class AppDevelopmentController : Controller
{
    private readonly IAppDevelopmentService _appDevelopmentService;
    private readonly IRepository _repository;
    private readonly ILayoutService _layoutService;
    private readonly IMediator _mediator;
    private readonly IAppVersionService _appVersionService;
    private readonly IRepoCheckout _checkout;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppDevelopmentController"/> class.
    /// </summary>
    /// <param name="appDevelopmentService">The app development service</param>
    /// <param name="repositoryService">The application repository service</param>
    /// <param name="layoutService">An <see cref="ILayoutService"/></param>
    /// <param name="mediator"></param>
    /// <param name="appVersionService">The app version service</param>
    /// <param name="checkout">Holds the lock on the checkout while its files change.</param>
    public AppDevelopmentController(
        IAppDevelopmentService appDevelopmentService,
        IRepository repositoryService,
        ILayoutService layoutService,
        IMediator mediator,
        IAppVersionService appVersionService,
        IRepoCheckout checkout
    )
    {
        _appDevelopmentService = appDevelopmentService;
        _repository = repositoryService;
        _layoutService = layoutService;
        _mediator = mediator;
        _appVersionService = appVersionService;
        _checkout = checkout;
    }

    /// <summary>
    /// Get all form layouts
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of the layout set to get layouts for</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The model representation as JSON</returns>
    [HttpGet]
    [UseSystemTextJson]
    [Route("form-layouts")]
    public async Task<IActionResult> GetFormLayouts(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            Dictionary<string, JsonNode?> formLayouts = await _appDevelopmentService.GetFormLayouts(
                editingContext,
                layoutSetName,
                cancellationToken
            );
            return Ok(formLayouts);
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest(exception.Message);
        }
    }

    /// <summary>
    /// Save form layout as JSON
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of layoutSet the specific layout belongs to</param>
    /// <param name="layoutName">The name of the form layout to be saved.</param>
    /// <param name="formLayoutPayload">A json object with, layout, the content to be saved, and the componentIdsChange: If componentIDs have been changed, this event includes info to perform the change across the app</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A success message if the save was successful</returns>
    [HttpPost]
    [UseSystemTextJson]
    [Route("form-layout/{layoutName}")]
    public async Task<ActionResult> SaveFormLayout(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        [FromRoute] string layoutName,
        [FromBody] FormLayoutPayload formLayoutPayload,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            Dictionary<string, JsonNode?> formLayouts = await _appDevelopmentService.GetFormLayouts(
                editingContext,
                layoutSetName,
                cancellationToken
            );
            await _appDevelopmentService.SaveFormLayout(
                edit.Files,
                layoutSetName,
                layoutName,
                formLayoutPayload.Layout,
                cancellationToken
            );

            if (formLayoutPayload.ComponentIdsChange is not null && !string.IsNullOrEmpty(layoutSetName))
            {
                foreach (
                    var componentIdChange in formLayoutPayload.ComponentIdsChange.Where(
                        (componentIdChange) => componentIdChange.OldComponentId != componentIdChange.NewComponentId
                    )
                )
                {
                    if (componentIdChange.NewComponentId == null)
                    {
                        await _mediator.Publish(
                            new ComponentDeletedEvent
                            {
                                ComponentId = componentIdChange.OldComponentId,
                                LayoutSetName = layoutSetName,
                                Files = edit.Files,
                            },
                            cancellationToken
                        );
                    }
                    await _mediator.Publish(
                        new ComponentIdChangedEvent
                        {
                            OldComponentId = componentIdChange.OldComponentId,
                            NewComponentId = componentIdChange.NewComponentId,
                            LayoutSetName = layoutSetName,
                            Files = edit.Files,
                        },
                        cancellationToken
                    );
                }
            }
            if (!formLayouts.ContainsKey(layoutName) && layoutSetName is not null)
            {
                LayoutSetConfig layoutSetConfig = await _appDevelopmentService.GetLayoutSetConfig(
                    editingContext,
                    layoutSetName,
                    cancellationToken
                );
                await _mediator.Publish(
                    new LayoutPageAddedEvent
                    {
                        LayoutSetConfig = layoutSetConfig,
                        LayoutName = layoutName,
                        Files = edit.Files,
                    },
                    cancellationToken
                );
            }
            return Ok();
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
    }

    /// <summary>
    /// Delete a form layout
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">The name of the layout set the specific layout belongs to</param>
    /// <param name="layoutName">The form layout to be deleted</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A success message if the save was successful</returns>
    [HttpDelete]
    [Route("form-layout/{layoutName}")]
    public async Task<ActionResult> DeleteFormLayout(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        [FromRoute] string layoutName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            await _mediator.Publish(
                new LayoutPageDeletedEvent
                {
                    Files = edit.Files,
                    LayoutSetName = layoutSetName,
                    LayoutName = layoutName,
                },
                cancellationToken
            );

            _appDevelopmentService.DeleteFormLayout(edit.Files, layoutSetName, layoutName);

            return Ok();
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
    }

    /// <summary>
    /// Update a form layout name
    /// </summary>
    /// <param name="newName">The new name of the form layout.</param>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of the layout set the specific layout belongs to</param>
    /// <param name="layoutName">The current name of the form layout</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A success message if the save was successful</returns>
    [HttpPost]
    [Route("form-layout-name/{layoutName}")]
    public async Task<ActionResult> UpdateFormLayoutName(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        [FromRoute] string layoutName,
        [FromBody] string newName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            _appDevelopmentService.UpdateFormLayoutName(edit.Files, layoutSetName, layoutName, newName);
            await _mediator.Publish(
                new LayoutPageIdChangedEvent
                {
                    Files = edit.Files,
                    LayoutSetName = layoutSetName,
                    LayoutName = layoutName,
                    NewLayoutName = newName,
                },
                cancellationToken
            );
            return Ok();
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
    }

    /// <summary>
    /// Saves the layout settings for an app without layout sets
    /// </summary>
    /// <param name="layoutSetName">Name of the layout set the layout settings belong to</param>
    /// <param name="layoutSettings">The data to be saved</param>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A success message if the save was successful</returns>
    [HttpPost]
    [UseSystemTextJson]
    [Route("layout-settings")]
    public async Task<ActionResult> SaveLayoutSettings(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        [FromBody] JsonNode layoutSettings,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        try
        {
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            await _appDevelopmentService.SaveLayoutSettings(
                edit.Files,
                layoutSettings,
                layoutSetName,
                cancellationToken
            );
            return Ok();
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
    }

    /// <summary>
    /// Gets the layout settings for an app without layoutSets
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of the layout set the specific layout settings belong to</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The content of the settings file</returns>
    [HttpGet]
    [UseSystemTextJson]
    [Route("layout-settings")]
    public async Task<IActionResult> GetLayoutSettings(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            var layoutSettings = await _appDevelopmentService.GetLayoutSettings(
                editingContext,
                layoutSetName,
                cancellationToken
            );
            return Ok(layoutSettings);
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest(exception);
        }
    }

    /// <summary>
    /// Updates validation on navigation settings for multiple layout sets based on grouped configurations
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="settings">List of grouped validation navigation settings to apply</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The updated list of grouped validation navigation settings</returns>
    [HttpPost("layout-settings/validation-on-navigation")]
    [UseSystemTextJson]
    public async Task<IActionResult> UpdateValidationOnNavigationLayoutSettings(
        string org,
        string app,
        [FromBody] List<ValidationOnNavigationDto> settings,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
        LayoutSetsModel layoutSetsModel = await _appDevelopmentService.GetLayoutSetsExtended(
            editingContext,
            cancellationToken
        );

        var taskSettingsMap = new Dictionary<string, ValidationOnNavigation>();

        foreach (var settingGroup in settings)
        {
            if (settingGroup.Tasks == null || !settingGroup.Tasks.Any())
            {
                continue;
            }

            var validationSettings = new ValidationOnNavigation { Show = settingGroup.Show, Page = settingGroup.Page };

            foreach (var taskId in settingGroup.Tasks)
            {
                taskSettingsMap[taskId] = validationSettings;
            }
        }

        foreach (var layoutSet in layoutSetsModel.Sets)
        {
            try
            {
                LayoutSettings layoutSettings = await _layoutService.GetLayoutSettings(
                    editingContext,
                    layoutSet.Id,
                    cancellationToken
                );
                layoutSettings.Pages ??= new Pages();

                taskSettingsMap.TryGetValue(layoutSet.Id, out var newValidationSettings);

                if (HasValidationSettingsChanged(layoutSettings.Pages.ValidationOnNavigation, newValidationSettings))
                {
                    layoutSettings.Pages.ValidationOnNavigation = newValidationSettings;

                    await _appDevelopmentService.SaveLayoutSettings(
                        edit.Files,
                        JsonSerializer.SerializeToNode(layoutSettings)
                            ?? throw new JsonException("Failed to serialize layout settings."),
                        layoutSet.Id,
                        cancellationToken
                    );
                }
            }
            catch (FileNotFoundException)
            {
                if (taskSettingsMap.TryGetValue(layoutSet.Id, out var validationSettings))
                {
                    var newLayoutSettings = new LayoutSettings
                    {
                        Pages = new Pages { ValidationOnNavigation = validationSettings },
                    };

                    await _appDevelopmentService.SaveLayoutSettings(
                        edit.Files,
                        JsonSerializer.SerializeToNode(newLayoutSettings)
                            ?? throw new JsonException("Failed to serialize layout settings."),
                        layoutSet.Id,
                        cancellationToken
                    );
                }
            }
        }
        return await GetValidationOnNavigationLayoutSettings(org, app, cancellationToken);
    }

    private static bool HasValidationSettingsChanged(
        ValidationOnNavigation? existingSettings,
        ValidationOnNavigation? incomingSettings
    )
    {
        if (existingSettings == null && incomingSettings == null)
        {
            return false;
        }
        if (existingSettings == null || incomingSettings == null)
        {
            return true;
        }
        if (existingSettings.Page != incomingSettings.Page)
        {
            return true;
        }
        if (existingSettings.Show == null && incomingSettings.Show == null)
        {
            return false;
        }
        if (existingSettings.Show == null || incomingSettings.Show == null)
        {
            return true;
        }
        bool showListsAreDifferent = !existingSettings
            .Show.OrderBy(x => x)
            .SequenceEqual(incomingSettings.Show.OrderBy(x => x));
        return showListsAreDifferent;
    }

    /// <summary>
    /// Gets validation on navigation settings grouped by shared show/page values across all layout sets
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A list of grouped validation navigation settings</returns>
    [HttpGet("layout-settings/validation-on-navigation")]
    [UseSystemTextJson]
    public async Task<IActionResult> GetValidationOnNavigationLayoutSettings(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

            LayoutSetsModel layoutSetsModel = await _appDevelopmentService.GetLayoutSetsExtended(
                editingContext,
                cancellationToken
            );

            var settingsWithIds = new List<(string Id, LayoutSettings Settings)>();
            foreach (var layoutSet in layoutSetsModel.Sets)
            {
                LayoutSettings settings = await _layoutService.GetLayoutSettings(
                    editingContext,
                    layoutSet.Id,
                    cancellationToken
                );
                if (settings != null)
                {
                    settingsWithIds.Add((layoutSet.Id, settings));
                }
            }

            var result = settingsWithIds
                .Where(item => item.Settings?.Pages?.ValidationOnNavigation != null)
                .Select(item => new
                {
                    item.Id,
                    Show = item.Settings.Pages!.ValidationOnNavigation!.Show,
                    Page = item.Settings.Pages.ValidationOnNavigation.Page,
                })
                .GroupBy(x => new { ShowKey = x.Show != null ? string.Join(",", x.Show.OrderBy(s => s)) : "", x.Page })
                .Select(group => new ValidationOnNavigationDto
                {
                    Tasks = group.Select(x => x.Id).ToList(),
                    Show = group.First().Show!,
                    Page = group.First().Page!,
                })
                .ToList();

            return Ok(result);
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest(exception);
        }
    }

    /// <summary>
    /// Gets pages in each layout set grouped by their shared validationOnNavigation settings.
    /// Each page's validationOnNavigation is read from the top-level property of its layout file.
    /// Only pages that have validationOnNavigation configured are included.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A list of page groups per layout set, each sharing the same validationOnNavigation settings</returns>
    [HttpGet("layout-settings/validation-on-navigation/pages")]
    [UseSystemTextJson]
    public async Task<IActionResult> GetValidationOnNavigationPageSettings(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

            LayoutSetsModel layoutSetsModel = await _appDevelopmentService.GetLayoutSetsExtended(
                editingContext,
                cancellationToken
            );

            var result = new List<PageValidationOnNavigationDto>();

            foreach (var layoutSet in layoutSetsModel.Sets)
            {
                Dictionary<string, JsonNode?> layouts = await _appDevelopmentService.GetFormLayouts(
                    editingContext,
                    layoutSet.Id,
                    cancellationToken
                );

                var layoutsWithNavigation = new List<(string PageName, ValidationOnNavigation Navigation)>();
                foreach ((string pageName, JsonNode? layout) in layouts)
                {
                    ValidationOnNavigation? navigation = layout?["data"]?[
                        "validationOnNavigation"
                    ]?.Deserialize<ValidationOnNavigation>();
                    if (navigation is not null)
                    {
                        layoutsWithNavigation.Add((pageName, navigation));
                    }
                }

                IEnumerable<PageValidationOnNavigationDto> groups = layoutsWithNavigation
                    .GroupBy(x => new
                    {
                        Page = x.Navigation.Page ?? string.Empty,
                        ShowKey = x.Navigation.Show != null
                            ? string.Join(",", x.Navigation.Show.OrderBy(s => s))
                            : string.Empty,
                    })
                    .Select(group => new PageValidationOnNavigationDto
                    {
                        Task = layoutSet.Id,
                        Pages = [.. group.Select(x => x.PageName)],
                        Page = group.Key.Page,
                        Show = group.First().Navigation.Show?.OrderBy(s => s).ToList() ?? [],
                    });

                result.AddRange(groups);
            }

            return Ok(result);
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest(exception);
        }
    }

    /// <summary>
    /// Updates validationOnNavigation settings for individual pages by writing to each page's layout file.
    /// Pages included in a group get their data.validationOnNavigation set; pages not in any group have it removed.
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="pageSettings">List of page validation groups to update.</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpPost("layout-settings/validation-on-navigation/pages")]
    [UseSystemTextJson]
    public async Task<IActionResult> UpdateValidationOnNavigationPageSettings(
        string org,
        string app,
        [FromBody] List<PageValidationOnNavigationDto> pageSettings,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            LayoutSetsModel layoutSetsModel = await _appDevelopmentService.GetLayoutSetsExtended(
                editingContext,
                cancellationToken
            );

            foreach (var layoutSet in layoutSetsModel.Sets)
            {
                Dictionary<string, JsonNode?> layouts = await _appDevelopmentService.GetFormLayouts(
                    editingContext,
                    layoutSet.Id,
                    cancellationToken
                );

                var validationGroupsForLayoutSet = pageSettings.Where(g => g.Task == layoutSet.Id).ToList();

                foreach ((string pageName, JsonNode? layoutNode) in layouts)
                {
                    PageValidationOnNavigationDto? matchingGroupForPage = validationGroupsForLayoutSet.FirstOrDefault(
                        g => g.Pages.Contains(pageName)
                    );

                    if (layoutNode is null)
                    {
                        continue;
                    }

                    JsonObject? dataNode = layoutNode["data"]?.AsObject();
                    if (dataNode is null)
                    {
                        continue;
                    }

                    ValidationOnNavigation? existingValidation = dataNode["validationOnNavigation"]
                        ?.Deserialize<ValidationOnNavigation>();
                    ValidationOnNavigation? newValidation =
                        matchingGroupForPage != null
                            ? new ValidationOnNavigation
                            {
                                Page = matchingGroupForPage.Page,
                                Show = matchingGroupForPage.Show?.OrderBy(s => s).ToList(),
                            }
                            : null;

                    if (!HasValidationSettingsChanged(existingValidation, newValidation))
                    {
                        continue;
                    }

                    if (newValidation != null)
                    {
                        dataNode["validationOnNavigation"] = JsonSerializer.SerializeToNode(newValidation);
                    }
                    else
                    {
                        dataNode.Remove("validationOnNavigation");
                    }

                    await _appDevelopmentService.SaveFormLayout(
                        edit.Files,
                        layoutSet.Id,
                        pageName,
                        layoutNode,
                        cancellationToken
                    );
                }
            }

            return Ok();
        }
        catch (FileNotFoundException exception)
        {
            return NotFound(exception.Message);
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest(exception);
        }
    }

    /// <summary>
    /// Get all names of layouts across layoutSets
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A string array of all layout names without file extension in all sets</returns>
    [HttpGet]
    [UseSystemTextJson]
    [Route("layout-names")]
    public async Task<IActionResult> GetLayoutNames(string org, string app, CancellationToken cancellationToken)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
        string[] layoutNames = await _appDevelopmentService.GetLayoutNames(editingContext, cancellationToken);
        return Ok(layoutNames);
    }

    /// <summary>
    /// Gets a list of all data model IDs present in application metadata
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="onlyUnReferenced">If true only model IDs without task_id ref in app metadata is returned</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns></returns>
    [HttpGet]
    [UseSystemTextJson]
    [Route("model-ids")]
    public async Task<IActionResult> GetAppMetadataDataModelIds(
        string org,
        string app,
        CancellationToken cancellationToken,
        [FromQuery] bool onlyUnReferenced = false
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        IEnumerable<string> dataModelIds = await _appDevelopmentService.GetAppMetadataModelIds(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer),
            onlyUnReferenced,
            cancellationToken
        );
        return Ok(dataModelIds);
    }

    /// <summary>
    /// Return JSON presentation of the model
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of current layoutSet in ux-editor that edited layout belongs to</param>
    /// <param name="dataModelName">Name of data model to fetch</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The model as JSON</returns>
    [HttpGet]
    [UseSystemTextJson]
    [Route("model-metadata")]
    public async Task<IActionResult> GetModelMetadata(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        [FromQuery] string? dataModelName,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        ModelMetadata modelMetadata = await _appDevelopmentService.GetModelMetadata(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer),
            layoutSetName,
            dataModelName,
            cancellationToken
        );

        return Ok(modelMetadata);
    }

    [HttpGet("layout-sets/extended")]
    [UseSystemTextJson]
    public async Task<IEnumerable<LayoutSetDto>> GetLayoutSetsExtended(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        LayoutSetsModel layoutSetsModel = await _appDevelopmentService.GetLayoutSetsExtended(
            editingContext,
            cancellationToken
        );

        IEnumerable<LayoutSetDto> layoutSetDtoList = await Task.WhenAll(
            layoutSetsModel.Sets.Select(
                async (layoutSet) =>
                {
                    LayoutSetDto layoutSetDto = layoutSet.ToDto();
                    string layoutSetId = layoutSet.Id;
                    LayoutSettings layoutSettings = await _layoutService.GetLayoutSettings(editingContext, layoutSetId);
                    PagesDto pages = PagesDto.From(layoutSettings);
                    layoutSetDto.PageCount =
                        pages.Groups != null ? pages.Groups.Sum(group => group.Pages.Count) : pages.Pages!.Count;

                    return layoutSetDto;
                }
            )
        );
        return layoutSetDtoList;
    }

    [HttpGet("layout-sets/validation-on-navigation")]
    [UseSystemTextJson]
    public async Task<IActionResult> GetValidationOnNavigationLayoutSets(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        ValidationOnNavigation? config = await _appDevelopmentService.GetValidationOnNavigationLayoutSets(
            editingContext,
            cancellationToken
        );

        return Ok(config);
    }

    [HttpPost("layout-sets/validation-on-navigation")]
    [UseSystemTextJson]
    public async Task<IActionResult> SaveValidationOnNavigationLayoutSets(
        string org,
        string app,
        [FromBody] ValidationOnNavigation config,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
        await _appDevelopmentService.SaveValidationOnNavigationLayoutSets(edit.Files, config, cancellationToken);

        return Ok();
    }

    [HttpDelete("layout-sets/validation-on-navigation")]
    public async Task<IActionResult> DeleteValidationOnNavigationLayoutSets(
        string org,
        string app,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
        await _appDevelopmentService.SaveValidationOnNavigationLayoutSets(edit.Files, null, cancellationToken);

        return Ok();
    }

    /// <summary>
    /// Get rule handler in JSON structure
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of the layout set the specific rule handler belong to</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The model representation as JSON</returns>
    [HttpGet]
    [Route("rule-handler")]
    public async Task<IActionResult> GetRuleHandler(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            string ruleHandler = await _appDevelopmentService.GetRuleHandler(
                editingContext,
                layoutSetName,
                cancellationToken
            );
            return Content(ruleHandler);
        }
        catch (FileNotFoundException)
        {
            return NoContent();
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest($"Could not get rule handler: {exception}");
        }
    }

    /// <summary>
    /// Save rule handler in JSON structure
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of the layout set the specific rule handler belong to</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The model representation as JSON</returns>
    [HttpPost]
    [Route("rule-handler")]
    public async Task<IActionResult> SaveRuleHandler(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            using StreamReader reader = new(Request.Body);
            string content = await reader.ReadToEndAsync(cancellationToken);
            await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
            await _appDevelopmentService.SaveRuleHandler(edit.Files, content, layoutSetName, cancellationToken);

            return NoContent();
        }
        catch (IOException)
        {
            return BadRequest("Could not save rule handler");
        }
    }

    /// <summary>
    /// Save rule configuration
    /// </summary>
    /// <param name="ruleConfig">The code list data to save</param>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of layout set</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>A success message if the save was successful</returns>
    [HttpPost]
    [UseSystemTextJson]
    [Route("rule-config")]
    public async Task<IActionResult> SaveRuleConfig(
        string org,
        string app,
        [FromBody] JsonNode ruleConfig,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
        await using IRepoEdit<IAppFiles> edit = await _checkout.Edit<IAppFiles>(editingContext, cancellationToken);
        try
        {
            await _appDevelopmentService.SaveRuleConfig(edit.Files, ruleConfig, layoutSetName, cancellationToken);
            return Ok();
        }
        catch (Exception exception)
        {
            return BadRequest($"Rule configuration could not be saved: {exception}");
        }
    }

    /// <summary>
    /// Get rule configuration
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <param name="layoutSetName">Name of layout set</param>
    /// <param name="cancellationToken">An <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>The model representation as JSON</returns>
    [HttpGet]
    [Route("rule-config")]
    public async Task<IActionResult> GetRuleConfig(
        string org,
        string app,
        [FromQuery] string? layoutSetName,
        CancellationToken cancellationToken
    )
    {
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
            var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
            string ruleConfig = await _appDevelopmentService.GetRuleConfig(
                editingContext,
                layoutSetName,
                cancellationToken
            );
            return Content(ruleConfig);
        }
        catch (FileNotFoundException)
        {
            // Return 204 because the file is not required to exist
            return NoContent();
        }
        catch (BadHttpRequestException exception)
        {
            return BadRequest($"Could not get rule configuration: {exception}");
        }
    }

    /// <summary>
    /// Gets widget settings for app
    /// </summary>
    /// <param name="org">Unique identifier of the organization responsible for the app.</param>
    /// <param name="app">Application identifier which is unique within an organization.</param>
    /// <returns>The widget settings for the app.</returns>
    [HttpGet]
    [Route("widget-settings")]
    public ActionResult GetWidgetSettings(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        string widgetSettings = _repository.GetWidgetSettings(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer)
        );
        return Ok(widgetSettings);
    }

    [HttpGet("app-version")]
    public ActionResult<VersionResponse> GetAppVersion(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);

        SemanticVersion? backendVersion = _appVersionService.GetAppLibVersion(editingContext);
        string? frontendVersion;

        // For v9 apps and onwards, Index.cshtml no longer exists and frontend major version aligns with backend major version.
        if (backendVersion is { Major: >= 9 })
        {
            frontendVersion = backendVersion.Major.ToString();
        }
        else
        {
            _appDevelopmentService.TryGetFrontendVersion(editingContext, out frontendVersion);
        }

        if (backendVersion is null && frontendVersion is null)
        {
            return NotFound();
        }

        return Ok(new VersionResponse { BackendVersion = backendVersion, FrontendVersion = frontendVersion });
    }
}
