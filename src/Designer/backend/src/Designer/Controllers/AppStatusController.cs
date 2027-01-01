using System.Threading;
using System.Threading.Tasks;
using Altinn.Platform.Storage.Interface.Enums;
using Altinn.Studio.Designer.Filters;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Altinn.Studio.Designer.Controllers;

/// <summary>
/// The status of an app, as committed in its applicationmetadata.json
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("/designer/api/{org}/{app:regex(^(?!datamodels$)[[a-z]][[a-z0-9-]]{{1,28}}[[a-z0-9]]$)}/app-status")]
public class AppStatusController(IAppStatusService appStatusService) : ControllerBase
{
    /// <summary>
    /// Gets the status committed on the remote branch that is checked out, which is the status a build gets
    /// </summary>
    [HttpGet]
    [UseSystemTextJson]
    public async Task<ActionResult<AppStatusResponse>> GetAppStatus(string org, string app)
    {
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        var editingContext = AltinnRepoEditingContext.FromOrgRepoDeveloper(org, app, developer);
        AppStatus? status = await appStatusService.GetCommittedAppStatus(editingContext);
        return Ok(new AppStatusResponse { Status = status });
    }

    /// <summary>
    /// Sets the status, and commits and pushes applicationmetadata.json alone. Responds 409 when the file has other
    /// uncommitted changes and the request does not say whether to include or discard them.
    /// </summary>
    [HttpPut]
    [UseSystemTextJson]
    public async Task<ActionResult<AppStatusResponse>> SetAppStatus(
        string org,
        string app,
        [FromBody] SetAppStatusRequest request,
        CancellationToken cancellationToken
    )
    {
        if (!request.Status.IsReleaseStatus())
        {
            return BadRequest($"App status must be {AppStatus.UnderDevelopment} or {AppStatus.Completed}.");
        }

        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);
        string token = await HttpContext.GetDeveloperAppTokenAsync();
        var authenticatedContext = AltinnAuthenticatedRepoEditingContext.FromOrgRepoDeveloperToken(
            org,
            app,
            developer,
            token
        );
        await appStatusService.SetAppStatus(
            authenticatedContext,
            request.Status,
            request.OtherChanges,
            cancellationToken
        );
        return Ok(new AppStatusResponse { Status = request.Status });
    }
}
