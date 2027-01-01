using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Exceptions.CodeList;
using Altinn.Studio.Designer.Helpers;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.ModelBinding.Constants;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Dto;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Organisation;
using LibGit2Sharp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Altinn.Studio.Designer.Controllers.Organisation;

/// <summary>
/// Controller containing actions related to code lists on organization level.
/// </summary>
[ApiController]
[Authorize]
[AutoValidateAntiforgeryToken]
[Route("designer/api/{org}/code-lists")]
public class OrgCodeListController : ControllerBase
{
    private readonly IOrgCodeListService _orgCodeListService;
    private readonly ILogger<OrgCodeListController> _logger;
    private readonly IRepoCheckout _checkout;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrgCodeListController"/> class.
    /// </summary>
    /// <param name="orgCodeListService">The CodeList service for organization level</param>
    /// <param name="logger">The logger</param>
    /// <param name="checkout">Holds the lock on the checkout while its files change.</param>
    public OrgCodeListController(
        IOrgCodeListService orgCodeListService,
        ILogger<OrgCodeListController> logger,
        IRepoCheckout checkout
    )
    {
        _orgCodeListService = orgCodeListService;
        _logger = logger;
        _checkout = checkout;
    }

    /// <summary>
    /// Fetches the contents of all the code lists belonging to the organization.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    /// <returns>List of <see cref="OptionListData" /> objects with all code lists belonging to the organization with data
    /// set if code list is valid, or hasError set if code list is invalid.</returns>
    [HttpGet]
    public async Task<ActionResult<List<OptionListData>>> GetCodeLists(
        string org,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

            List<OptionListData> codeLists = await _orgCodeListService.GetCodeLists(org, developer, cancellationToken);

            return Ok(codeLists);
        }
        catch (NotFoundException)
        {
            return NoContent();
        }
    }

    /// <summary>
    /// Publishes a code list to shared storage.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="requestBody">The publish request containing the code list title and data.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpPost]
    [ProducesResponseType(typeof(PublishedVersionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [Route("new/publish")]
    [Authorize(Policy = AltinnPolicy.MustHaveOrganizationPermission)]
    public async Task<ActionResult<PublishedVersionResponse>> PublishCodeList(
        string org,
        [FromBody] PublishCodeListRequest requestBody,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            string publishedVersion = await _orgCodeListService.PublishCodeList(org, requestBody, cancellationToken);
            PublishedVersionResponse response = new() { PublishedVersion = publishedVersion };
            return Ok(response);
        }
        catch (Exception ex) when (ex is ArgumentException or IllegalCodeListTitleException or ArgumentNullException)
        {
            _logger.LogError(ex, "Invalid request to publish codelist for org {Org}.", org);
            return BadRequest(
                new ProblemDetails { Title = "Invalid request", Status = StatusCodes.Status400BadRequest }
            );
        }
    }

    /// <summary>
    /// Creates or overwrites a code list.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="codeListId">Name of the code list.</param>
    /// <param name="codeList">Contents of the code list.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpPost]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [Route("{codeListId}")]
    public async Task<ActionResult<List<OptionListData>>> CreateCodeList(
        string org,
        [FromRoute] string codeListId,
        [FromBody] List<Option> codeList,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
            cancellationToken
        );
        List<OptionListData> codeLists = await _orgCodeListService.CreateCodeList(
            edit.Files,
            codeListId,
            codeList,
            cancellationToken
        );

        return Ok(codeLists);
    }

    /// <summary>
    /// Creates or overwrites a code list.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="codeListId">Name of the code list.</param>
    /// <param name="codeList">Contents of the code list.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpPut]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [Route("{codeListId}")]
    public async Task<ActionResult<List<OptionListData>>> UpdateCodeList(
        string org,
        [FromRoute] string codeListId,
        [FromBody] List<Option> codeList,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
            cancellationToken
        );
        List<OptionListData> codeLists = await _orgCodeListService.UpdateCodeList(
            edit.Files,
            codeListId,
            codeList,
            cancellationToken
        );

        return Ok(codeLists);
    }

    [HttpPut]
    [Route("change-name/{codeListId}")]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> UpdateCodeListId(
        string org,
        [FromRoute] string codeListId,
        [FromBody] string newCodeListId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        try
        {
            await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
                AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
                cancellationToken
            );
            _orgCodeListService.UpdateCodeListId(edit.Files, codeListId, newCodeListId);
            return Ok();
        }
        catch (NotFoundException ex)
        {
            return NotFound(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(ex.Message);
        }
    }

    /// <summary>
    /// Create new code list.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="file">File being uploaded.</param>
    /// <param name="cancellationToken"><see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpPost]
    [Route("upload")]
    public async Task<ActionResult<List<OptionListData>>> UploadCodeList(
        string org,
        [FromForm] IFormFile file,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        try
        {
            await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
                AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
                cancellationToken
            );
            List<OptionListData> codeLists = await _orgCodeListService.UploadCodeList(
                edit.Files,
                file,
                cancellationToken
            );
            return Ok(codeLists);
        }
        catch (JsonException e)
        {
            return BadRequest(e.Message);
        }
    }

    /// <summary>
    /// Deletes a code list.
    /// </summary>
    /// <param name="org">Unique identifier of the organization.</param>
    /// <param name="codeListId">Name of the code list.</param>
    /// <param name="cancellationToken">A <see cref="CancellationToken"/> that observes if operation is cancelled.</param>
    [HttpDelete]
    [Produces("application/json")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [Route("{codeListId}")]
    public async Task<ActionResult<List<OptionListData>>> DeleteCodeList(
        string org,
        [FromRoute] string codeListId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string developer = AuthenticationHelper.GetDeveloperUserName(HttpContext);

        await using IRepoEdit<IContentFiles> edit = await _checkout.Edit<IContentFiles>(
            AltinnRepoEditingContext.FromOrgRepoDeveloper(org, RepositoryNames.Content(org), developer),
            cancellationToken
        );
        bool codeListExists = await _orgCodeListService.CodeListExists(org, developer, codeListId, cancellationToken);
        if (!codeListExists)
        {
            return NotFound($"The code list file {codeListId}.json does not exist.");
        }

        List<OptionListData> codeLists = await _orgCodeListService.DeleteCodeList(
            edit.Files,
            codeListId,
            cancellationToken
        );
        return Ok(codeLists);
    }
}
