using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Infrastructure.ApiKeyAuth;
using Altinn.Studio.Designer.ModelBinding.Constants;
using Altinn.Studio.Designer.Repository.Models;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.Designer.Services.Models;
using Altinn.Studio.Designer.TypedHttpClients.AzureDevOps.Enums;
using Altinn.Studio.Designer.ViewModels.Request;
using Altinn.Studio.Designer.ViewModels.Response;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// Controller for creating, getting and updating releases
/// </summary>
[ApiController]
[Authorize(Policy = AltinnPolicy.MustHaveOrganizationPermission)]
[AllowApiKey]
[Route("/designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/releases")]
[TypeFilter(typeof(ConditionalAntiforgeryFilter))]
public class ReleasesController : ControllerBase
{
    private readonly IReleaseService _releaseService;

    /// <summary>
    /// Constructor
    /// </summary>
    /// <param name="releaseService">Release service</param>
    public ReleasesController(IReleaseService releaseService)
    {
        _releaseService = releaseService;
    }

    /// <summary>
    /// Gets releases based on a query
    /// </summary>
    /// <param name="org">Organization</param>
    /// <param name="app">Application name</param>
    /// <param name="query">Document query model</param>
    /// <returns>SearchResults of type ReleaseEntity</returns>
    [HttpGet]
    [ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Get))]
    public async Task<SearchResults<ReleaseEntity>> Get(string org, string app, [FromQuery] DocumentQueryModel query)
    {
        SearchResults<ReleaseEntity> releases = await _releaseService.GetAsync(org, app, query);

        List<ReleaseEntity> laggingReleases = releases
            .Results.Where(d =>
                d.Build.Status.Equals(BuildStatus.InProgress) && d.Build.Started!.Value.AddMinutes(2) < DateTime.UtcNow
            )
            .ToList();

        foreach (ReleaseEntity release in laggingReleases)
        {
            await _releaseService.UpdateAsync(release.Build.Id, release.Org);
        }

        return releases;
    }

    /// <summary>
    /// Creates a release
    /// </summary>
    /// <param name="org">Organization</param>
    /// <param name="app">Application name</param>
    /// <param name="createRelease">Release model</param>
    /// <returns>Created release</returns>
    [HttpPost]
    [Authorize(Policy = AltinnPolicy.MustHaveGiteaReleasePermission)]
    [ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))]
    public async Task<ActionResult<ReleaseEntity>> Create(
        string org,
        string app,
        [FromBody] CreateReleaseRequestViewModel createRelease
    )
    {
        ReleaseEntity release = createRelease.ToEntityModel();
        release.Org = org;
        release.App = app;

        if (!ModelState.IsValid)
        {
            return BadRequest(ModelState);
        }

        try
        {
            return Created(string.Empty, await _releaseService.CreateAsync(release, createRelease.AppStatus));
        }
        catch (ReleaseRefusedException ex)
        {
            // Without the exception's message, since the frontend words each problem itself.
            ProblemDetails details = ProblemDetailsUtils.GenerateProblemDetails(ex.Code, HttpStatusCode.BadRequest);
            details.Extensions.Add("problems", ex.Problems);
            return BadRequest(details);
        }
    }
}
